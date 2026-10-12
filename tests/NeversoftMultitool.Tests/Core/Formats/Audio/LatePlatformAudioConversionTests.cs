using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies bounded late-platform conversion without requiring an external decoder or private corpus.</summary>
public sealed class LatePlatformAudioConversionTests
{
    private static readonly short[] Samples = [short.MinValue, short.MaxValue, 123, -456, 789, -321, 0, 42];

    /// <summary>Publishes known PCM from the exact admitted encoded range and retires only owned cursors and scratch.</summary>
    /// <param name="kind">Raw MPEG, FSB MPEG, FSB IMA or XMA1.</param>
    /// <param name="forwardOnly">Whether the original occurrence requires a bounded snapshot.</param>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(1, true)]
    public void SourceConversionStagesExactRangesAndKnownPcm(int kind, bool forwardOnly)
    {
        using var directory = new CompressedAudioCancellationDirectory();
        var data = Fixture(kind);
        var original = data.ToArray();
        var encoded = kind == 1 ? LatePlatformAudioTests.BuildMp3(257) : data;
        using var cursor = new LatePlatformAudioTestStream(data, seekable: !forwardOnly);
        using var source = new LatePlatformAudioTestSource(FileName(kind), () => cursor);
        string? stagedPath = null;

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            stagedPath = input;
            Assert.EndsWith(kind switch { 0 or 1 => ".mp3", 2 => ".fsb", _ => ".xma" }, input, StringComparison.Ordinal);
            Assert.Equal(encoded, File.ReadAllBytes(input));
            WavWriter.WritePcm16(output, Rate(kind), Channels(kind), Samples);
            error = string.Empty;
            return true;
        }

        var result = LatePlatformAudio.ConvertSourceToWav(source, FileName(kind), "converted", directory.Path,
            Decode, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        AssertKnownPcm(Path.Combine(directory.Path, "converted.wav"), Rate(kind), Channels(kind));
        Assert.Equal(original, data);
        Assert.NotNull(stagedPath);
        Assert.False(File.Exists(stagedPath));
        Assert.Single(Directory.EnumerateFiles(directory.Path));
        Assert.True(cursor.Closed);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A byte-identical unpadded MPEG destination retains its exact old diagnostic without decoding or replacing it.</summary>
    [Fact]
    public void SourceFsbPreservesProtectedEncodedOutputDiagnostic()
    {
        using var directory = new CompressedAudioCancellationDirectory();
        var encoded = LatePlatformAudioTests.BuildMp3();
        var destination = Path.Combine(directory.Path, "protected.wav");
        File.WriteAllBytes(destination, encoded);
        using var cursor = new LatePlatformAudioTestStream(LatePlatformAudioTests.BuildPs3FsbMp3());
        using var source = new LatePlatformAudioTestSource("voice.wav.ps3", () => cursor);

        bool Decode(string input, string output, out string error, CancellationToken token) =>
            throw new InvalidOperationException("Protected encoded bytes must not reach decoding.");

        var result = LatePlatformAudio.ConvertSourceToWav(source, source.EntryName, "protected", directory.Path,
            Decode, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("output path is byte-identical to the protected compressed audio input", result.ErrorMessage);
        Assert.Equal(encoded, File.ReadAllBytes(destination));
        Assert.Single(Directory.EnumerateFiles(directory.Path));
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>An ordinary decoder failure preserves the prior WAV and removes owned encoded and output scratch.</summary>
    [Fact]
    public void SourceDecoderFailurePreservesExistingDestination()
    {
        using var directory = new CompressedAudioCancellationDirectory();
        var destination = Path.Combine(directory.Path, "converted.wav");
        WavWriter.WritePcm16(destination, 48000, 2, Samples);
        var original = File.ReadAllBytes(destination);
        using var cursor = new LatePlatformAudioTestStream(LatePlatformAudioTests.BuildPs3FsbIma());
        using var source = new LatePlatformAudioTestSource("effect.wav.ps3", () => cursor);

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            File.WriteAllBytes(output, "partial"u8.ToArray());
            error = "decode failed";
            return false;
        }

        var result = LatePlatformAudio.ConvertSourceToWav(source, source.EntryName, "converted", directory.Path,
            Decode, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("decode failed", result.ErrorMessage);
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Single(Directory.EnumerateFiles(directory.Path));
        Assert.True(cursor.Closed);
    }

    /// <summary>Cancellation or actual source failure inside encoded staging prevents decoding and preserves prior output.</summary>
    /// <param name="cancel">Whether the controlled copy interruption is cancellation rather than source I/O.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedCopyPreservesOriginalFailureAndDestination(bool cancel)
    {
        using var directory = new CompressedAudioCancellationDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var failure = new IOException("Original encoded copy source failed.");
        var destination = Path.Combine(directory.Path, "converted.wav");
        WavWriter.WritePcm16(destination, 44100, 1, Samples);
        var original = File.ReadAllBytes(destination);
        LatePlatformAudioTestStream? cursor = null;
        cursor = new LatePlatformAudioTestStream(LatePlatformAudioTests.BuildMp3(32))
        {
            AfterRead = () =>
            {
                if (cursor is { BytesRead: > 4096 })
                {
                    Assert.True(Directory.EnumerateFiles(directory.Path, "*", SearchOption.AllDirectories).Count() > 1);
                    if (cancel)
                    {
                        cancellation.Cancel();
                    }
                    else
                    {
                        throw failure;
                    }
                }
            }
        };
        using var ownedCursor = cursor;
        using var source = new LatePlatformAudioTestSource("voice.wav.ps3", () => cursor);

        bool Decode(string input, string output, out string error, CancellationToken token) =>
            throw new InvalidOperationException("Interrupted preparation must not decode.");

        var actual = Assert.ThrowsAny<Exception>(() => LatePlatformAudio.ConvertSourceToWav(source, source.EntryName,
            "converted", directory.Path, Decode, cancellation.Token));

        if (cancel)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
        }
        else
        {
            Assert.Same(failure, actual);
        }
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Single(Directory.EnumerateFiles(directory.Path));
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Marked decoder retirement keeps output then encoded input then original cursor and source lease in order.</summary>
    /// <param name="physical">Whether the physical FSB path's outer failure boundary is exercised.</param>
    /// <returns>Completion after a failed upstream release and successful explicit retry.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkedFsbFailureRetainsPreparedInputBeforeOriginalSource(bool physical)
    {
        using var directory = new CompressedAudioCancellationDirectory();
        var data = LatePlatformAudioTests.BuildPs3FsbMp3();
        var path = Path.Combine(directory.Path, "voice.wav.ps3");
        if (physical)
        {
            await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);
        }
        var order = new List<string>();
        var process = new AssetInputRetirementFixture("process", order, failures: 1);
        var lease = new AssetInputRetirementFixture("lease", order);
        var failure = new IOException("Decoder is still draining.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = new ExploreArchiveOwner(process);
        string? preparedPath = null;
        using var cursor = new LatePlatformAudioTestStream(data)
        {
            BeforeClose = () =>
            {
                Assert.False(File.Exists(preparedPath));
                order.Add("cursor");
            }
        };
        using var source = new LatePlatformAudioTestSource("voice.wav.ps3", () => cursor);

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            preparedPath = input;
            File.WriteAllBytes(output, "partial"u8.ToArray());
            throw failure;
        }

        var actual = physical
            ? Assert.Throws<IOException>(() => LatePlatformAudio.ConvertToWav(path, "converted", directory.Path,
                Decode, TestContext.Current.CancellationToken))
            : Assert.Throws<IOException>(() => LatePlatformAudio.ConvertSourceToWav(source, source.EntryName,
                "converted", directory.Path, Decode, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.NotNull(preparedPath);
        Assert.Equal(preparedPath, actual.Data[LatePlatformAudio.PreparedInputPathDataKey]);
        Assert.True(File.Exists(preparedPath));
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Assert.Same(process.Failure, await Assert.ThrowsAsync<IOException>(() => RetireAttemptAsync(owner)));
        Assert.True(File.Exists(preparedPath));
        Assert.False(cursor.Closed);
        Assert.Equal(0, lease.Attempts);
        await RetireAttemptAsync(owner);
        Assert.False(File.Exists(preparedPath));
        Assert.Equal(1, lease.Attempts);
        if (!physical)
        {
            Assert.True(cursor.Closed);
            Assert.Equal(["process", "process", "cursor", "lease"], order);
        }
        else
        {
            Assert.Equal(["process", "process", "lease"], order);
        }
        Assert.False(File.Exists(Path.Combine(directory.Path, "converted.wav")));
        Assert.False(source.Disposed);
    }

    /// <summary>A real failed private-input deletion retains the completed WAV and original source until retry.</summary>
    /// <returns>Completion after releasing the intentional Windows file lock and retrying ordered cleanup.</returns>
    [Fact]
    public async Task FailedPreparedFileDeletionRetainsCompletedResultAndSource()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "This fixture uses Windows sharing-denial semantics.");
        using var directory = new CompressedAudioCancellationDirectory();
        FileStream? heldInput = null;
        string? preparedPath = null;
        using var cursor = new LatePlatformAudioTestStream(LatePlatformAudioTests.BuildPs3FsbIma())
        {
            BeforeClose = () => Assert.False(File.Exists(preparedPath))
        };
        using var source = new LatePlatformAudioTestSource("effect.wav.ps3", () => cursor);

        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            preparedPath = input;
            heldInput = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            WavWriter.WritePcm16(output, 48000, 1, Samples);
            error = string.Empty;
            return true;
        }

        try
        {
            var actual = Assert.Throws<IOException>(() => LatePlatformAudio.ConvertSourceToWav(source, source.EntryName,
                "converted", directory.Path, Decode, TestContext.Current.CancellationToken));
            var result = Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]);
            Assert.True(result.Success);
            AssertKnownPcm(Path.Combine(directory.Path, "converted.wav"), 48000, 1);
            Assert.True(File.Exists(preparedPath));
            Assert.False(cursor.Closed);
            var retirement = AudioSourceInput.GetRetirement(actual);
            Assert.NotNull(retirement);
            if (heldInput is not null)
            {
                await heldInput.DisposeAsync();
                heldInput = null;
            }
            await retirement.DisposeAsync();
            Assert.False(File.Exists(preparedPath));
            Assert.True(cursor.Closed);
            Assert.False(source.Disposed);
        }
        finally
        {
            if (heldInput is not null)
            {
                await heldInput.DisposeAsync();
            }
        }
    }

    /// <summary>Awaits one fresh retirement attempt while preserving the exact ordered owner's failure.</summary>
    /// <param name="owner">The retained process, input, cursor and lease sequence.</param>
    /// <returns>Completion after that attempt settles.</returns>
    private static async Task RetireAttemptAsync(MediaInputOwner owner) => await owner.DisposeAsync();

    /// <summary>Builds a large encoded fixture whose MPEG bank includes fifteen actual alignment bytes.</summary>
    /// <param name="kind">The supported source layout.</param>
    /// <returns>Synthetic complete encoded bytes.</returns>
    private static byte[] Fixture(int kind) => kind switch
    {
        0 => LatePlatformAudioTests.BuildMp3(257),
        1 => LatePlatformAudioTests.BuildPs3FsbMp3(257),
        2 => LatePlatformAudioTests.BuildPs3FsbIma(257, 2),
        _ => LatePlatformAudioTests.BuildXma(packetCount: 257)
    };

    /// <summary>Provides the original strict compound filename.</summary>
    /// <param name="kind">The encoded fixture layout.</param>
    /// <returns>A platform-qualified basename.</returns>
    private static string FileName(int kind) => kind == 3 ? "effect.wav.xen" : "voice.wav.ps3";

    /// <summary>Provides an independently authored fixture rate.</summary>
    /// <param name="kind">The encoded layout.</param>
    /// <returns>44,100 Hz MPEG or 48,000 Hz IMA/XMA.</returns>
    private static int Rate(int kind) => kind is 0 or 1 ? 44100 : 48000;

    /// <summary>Provides an independently authored fixture channel count.</summary>
    /// <param name="kind">The encoded layout.</param>
    /// <returns>Mono MPEG or stereo IMA/XMA.</returns>
    private static int Channels(int kind) => kind is 0 or 1 ? 1 : 2;

    /// <summary>Checks concrete PCM header fields and signed sample bytes independently of the writer implementation.</summary>
    /// <param name="path">The actual published WAV.</param>
    /// <param name="rate">The required authored rate.</param>
    /// <param name="channels">The required authored channel count.</param>
    private static void AssertKnownPcm(string path, int rate, int channels)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(44 + Samples.Length * 2, bytes.Length);
        Assert.Equal("RIFF"u8.ToArray(), bytes[..4]);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(20)));
        Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22)));
        Assert.Equal(rate, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24)));
        Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(34)));
        for (var index = 0; index < Samples.Length; index++)
        {
            Assert.Equal(Samples[index], BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(44 + index * 2)));
        }
    }
}
