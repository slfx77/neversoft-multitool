using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Preserves complete-input CLI preparation while exercising the existing bounded VAG source decoder.</summary>
public sealed class VagCompleteSourceConversionTests
{
    /// <summary>The sole filename expected from the independently planned mono conversion.</summary>
    private static readonly string[] PlannedOutputNames = ["planned.wav"];

    /// <summary>A complete read and rewind retain literal low-first SPU PCM, rate selection and borrowed-source ownership.</summary>
    /// <param name="seekable">Whether the original cursor exposes coordinates or requires the existing Shared snapshot.</param>
    /// <param name="rateOverride">Zero retains 22050 Hz; a positive value overrides the raw stream rate.</param>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 11025)]
    [InlineData(false, 11025)]
    public void CompleteSourceRetainsLiteralPcmAndBorrowedOwnership(bool seekable, int rateOverride)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = MonoBlock();
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("voice", () => cursor);

        var result = VagDecoder.ConvertCompleteSourceToWav(source, "planned", directory.Path, rateOverride,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(ExpectedMonoWave(rateOverride > 0 ? rateOverride : 22050),
            File.ReadAllBytes(Path.Combine(directory.Path, "planned.wav")));
        Assert.Equal(PlannedOutputNames, Directory.EnumerateFiles(directory.Path).Select(Path.GetFileName));
        Assert.True(cursor.BytesRead >= bytes.Length);
        Assert.InRange(cursor.MaximumRequested, 1, 65536);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Conversion consumes a partial raw tail and preserves the end marker without applying the discovery alignment gate.</summary>
    /// <param name="seekable">Whether the complete read runs directly or follows forward-source snapshot preparation.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PartialTailDoesNotBecomeExtensionlessAdmissionGate(bool seekable)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new BinkProbeTestStream(MonoBlock(), 19, maximumRead: 3, seekable: seekable);
        using var source = new WavePassThroughTestSource("partial-tail", () => cursor);

        var result = VagDecoder.ConvertCompleteSourceToWav(source, "tail", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(ExpectedMonoWave(22050), File.ReadAllBytes(Path.Combine(directory.Path, "tail.wav")));
        Assert.True(cursor.BytesRead >= 19);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A suffix read error after an early SPU end still escapes before codec publication and preserves cleanup diagnostics.</summary>
    /// <param name="seekable">Whether the original suffix fails during direct drain or forward-source preparation.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateReadFaultAfterEarlyEndCannotPublish(bool seekable)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "retained.wav");
        var previous = "previous complete output"u8.ToArray();
        File.WriteAllBytes(destination, previous);
        var failure = new IOException("Original tail failed after the first end-marked block.");
        var cleanup = new IOException("Independent original cursor cleanup failed.");
        using var cursor = new BinkProbeTestStream(MonoBlock(), 8192, maximumRead: 8, seekable: seekable)
        {
            FailAfterBytes = 6144,
            ReadFailure = failure,
            CloseFailure = cleanup
        };
        using var source = new WavePassThroughTestSource("late-fault", () => cursor);

        var actual = Assert.Throws<IOException>(() => VagDecoder.ConvertCompleteSourceToWav(source, "retained",
            directory.Path, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Same(cleanup, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.True(cursor.ReadFailureRaised);
        Assert.Equal(6144, cursor.BytesRead);
        Assert.Equal(previous, File.ReadAllBytes(destination));
        Assert.Equal(new[] { destination }, Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during the initial complete read retains the original token and creates no destination.</summary>
    /// <param name="seekable">Whether cancellation occurs in the direct drain or forward-source preparation.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellationAfterAnEndMarkedBlockStopsBeforePublication(bool seekable)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "not-created");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(MonoBlock(), 8192, maximumRead: 8, seekable: seekable);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead >= 6144)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("canceled-tail", () => cursor);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            VagDecoder.ConvertCompleteSourceToWav(source, "never", destination, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(6144, cursor.BytesRead);
        Assert.False(Directory.Exists(destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A lying retained extent cannot be accepted from its early end marker when the original cursor ends sooner.</summary>
    [Fact]
    public void TruncatedRetainedExtentFailsBeforeCodec()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new BinkProbeTestStream(MonoBlock(), 64, actualLength: 48, maximumRead: 3);
        using var source = new WavePassThroughTestSource("truncated", () => cursor);

        Assert.Throws<EndOfStreamException>(() => VagDecoder.ConvertCompleteSourceToWav(source, "never", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(48, cursor.BytesRead);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The legacy encoded-array ceiling rejects a virtual oversized source before any payload read or output.</summary>
    [Fact]
    public void EncodedArrayCapRejectsWithoutReadingOrPublishing()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new BinkProbeTestStream([], (long)Array.MaxLength + 1);
        using var source = new WavePassThroughTestSource("oversized", () => cursor);

        var failure = Assert.Throws<IOException>(() => VagDecoder.ConvertCompleteSourceToWav(source, "never", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal($"The audio source exceeds its {Array.MaxLength}-byte input limit.", failure.Message);
        Assert.Equal(0, cursor.BytesRead);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>An ordinarily invalid short carrier is fully read before retaining the decoder's existing error result.</summary>
    [Fact]
    public void MalformedCarrierResultStillReadsTheCompleteSource()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new BinkProbeTestStream([], 15, maximumRead: 3);
        using var source = new WavePassThroughTestSource("short", () => cursor);

        var result = VagDecoder.ConvertCompleteSourceToWav(source, "never", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("File too small to contain audio data", result.ErrorMessage);
        Assert.True(cursor.BytesRead >= 15);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Failed cursor retirement retains the exact exception and already completed output/result.</summary>
    [Fact]
    public void CursorCloseFailureRetainsCompletedOutputAndResult()
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = MonoBlock();
        var expected = new IOException("The original cursor reported a close failure.");
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length) { CloseFailure = expected };
        using var source = new WavePassThroughTestSource("close-fault", () => cursor);

        var actual = Assert.Throws<IOException>(() => VagDecoder.ConvertCompleteSourceToWav(source, "complete", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.True(Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]).Success);
        Assert.Equal(ExpectedMonoWave(22050), File.ReadAllBytes(Path.Combine(directory.Path, "complete.wav")));
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The registered operation forwards strict unprepared VAG policy before an early end marker can hide a tail fault.</summary>
    [Fact]
    public void RegisteredVagOperationHonorsCompleteInputBeforeDecoding()
    {
        using var directory = new AudioConversionTestDirectory();
        var expected = new IOException("Registered VAG input failed in its unread suffix.");
        using var cursor = new BinkProbeTestStream(MonoBlock(), 8192, maximumRead: 8)
        {
            ReadFailure = expected,
            FailAfterBytes = 6144
        };
        using var source = new WavePassThroughTestSource("operation", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", directory.Path, "never")
        {
            RequireCompleteVagInput = true
        };

        var actual = Assert.Throws<IOException>(() =>
            AudioConversionOperations.Execute(request, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(6144, cursor.BytesRead);
        Assert.True(cursor.ReadFailureRaised);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Prepared bytes keep precedence over strict source policy without opening or reading the original asset.</summary>
    [Fact]
    public void RegisteredVagOperationKeepsPreparedPayloadPriority()
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = MonoBlock();
        using var source = new WavePassThroughTestSource("prepared", () =>
            throw new InvalidOperationException("Prepared VAG input must not open its source."));
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", directory.Path, "prepared", 11025)
        {
            Payload = payload,
            RequireCompleteVagInput = true
        };

        var result = AudioConversionOperations.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(ExpectedMonoWave(11025), File.ReadAllBytes(Path.Combine(directory.Path, "prepared.wav")));
        Assert.Equal(MonoBlock(), payload);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A warmed one-MiB VAGp payload avoids an encoded-size array and complete decoded PCM allocation.</summary>
    /// <remarks>Only synchronous conversion is measured on the calling thread. Fixture creation, warmup and output
    /// checks stay outside the interval; this is a managed-allocation regression, not a process-memory benchmark.</remarks>
    [Fact]
    public void CompleteSourceWarmedPreparationAvoidsInputAndPcmArrays()
    {
        const int encodedBytes = 1024 * 1024;
        const long maximumAllocations = 512 * 1024;
        using var directory = new AudioConversionTestDirectory();
        using var warmCursor = new VagConversionTestStream("vagp", encodedBytes);
        using var warmSource = new WavePassThroughTestSource("warm", () => warmCursor);
        Assert.True(VagDecoder.ConvertCompleteSourceToWav(warmSource, "warm", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken).Success);
        using var cursor = new VagConversionTestStream("vagp", encodedBytes);
        using var source = new WavePassThroughTestSource("measured", () => cursor);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = VagDecoder.ConvertCompleteSourceToWav(source, "measured", directory.Path,
            cancellationToken: TestContext.Current.CancellationToken);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(allocated < maximumAllocations, $"Complete source conversion allocated {allocated:N0} managed bytes.");
        using var wave = File.OpenRead(Path.Combine(directory.Path, "measured.wav"));
        const int frames = encodedBytes / 16 * 28;
        Assert.Equal(44L + frames * 2L, wave.Length);
        Span<byte> header = stackalloc byte[44];
        wave.ReadExactly(header);
        Assert.True(header[..4].SequenceEqual("RIFF"u8));
        Assert.Equal(32000, BinaryPrimitives.ReadInt32LittleEndian(header[24..]));
        Assert.Equal(frames * 2, BinaryPrimitives.ReadInt32LittleEndian(header[40..]));
        Span<byte> samples = stackalloc byte[4];
        wave.ReadExactly(samples);
        Assert.True(samples.SequenceEqual(new byte[] { 1, 0, 2, 0 }));
        wave.Position = wave.Length - samples.Length;
        wave.ReadExactly(samples);
        Assert.True(samples.SequenceEqual(new byte[] { 1, 0, 2, 0 }));
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Supplies one filter-zero, shift-twelve SPU block with an end marker and literal low-first one/two samples.</summary>
    /// <returns>Sixteen authored encoded bytes, independent of any decoder or exporter.</returns>
    private static byte[] MonoBlock() => Convert.FromHexString("0C012121212121212121212121212121");

    /// <summary>Provides the independently specified 28-sample mono WAV, changing only its requested rate fields.</summary>
    /// <param name="rate">The expected source/default or explicit override sample rate.</param>
    /// <returns>A fixed 100-byte RIFF/WAVE oracle containing alternating signed PCM samples one and two.</returns>
    private static byte[] ExpectedMonoWave(int rate)
    {
        var bytes = Convert.FromHexString(
            "524946465C00000057415645666D742010000000010001002256000044AC0000020010006461746138000000"
            + "01000200010002000100020001000200010002000100020001000200"
            + "01000200010002000100020001000200010002000100020001000200");
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), rate * 2);
        return bytes;
    }
}
