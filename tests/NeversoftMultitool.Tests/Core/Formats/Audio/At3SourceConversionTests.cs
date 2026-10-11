using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks AT3 source preparation and actual playback-window trimming with only the final decoder substituted.</summary>
public sealed class At3SourceConversionTests
{
    /// <summary>A positioned fragmented source reaches the real fact-window and loop trim without materialization.</summary>
    /// <returns>Completion after source retirement, staged decoding, trimming and final publication.</returns>
    [Fact]
    public async Task PositionedSourceTrimsExactPcmAndAuthoredLoop()
    {
        using var directory = new VideoConversionTestDirectory();
        var encoded = BuildEstablishedProfile();
        byte[] carrier = [91, 92, 93, .. encoded];
        var original = carrier.ToArray();
        var memory = new MemoryStream(carrier, writable: false) { Position = 3 };
        using var cursor = new WavePassThroughTestStream(memory);
        using var source = new WavePassThroughTestSource("original.at3", () => cursor);
        var rawWave = BuildDecodedWave(44_100, 2, 4_096);
        string? stagedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // Supplies full decoder capacity; production WrapTranscoder must perform every crop and loop adjustment.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            stagedInput = input;
            stagedOutput = output;
            Assert.True(cursor.Closed);
            Assert.Equal(encoded, File.ReadAllBytes(input));
            File.WriteAllBytes(output, rawWave);
            Assert.True(File.Exists(input));
            error = "";
            return true;
        }

        var result = await At3Decoder.ConvertSourceAsync(source, "planned", directory.Path, Decode,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(1, calls);
        var wave = await File.ReadAllBytesAsync(Path.Combine(directory.Path, "planned.wav"),
            TestContext.Current.CancellationToken);
        Assert.Equal(240, wave.Length);
        var header = Convert.FromHexString(
            "52494646E800000057415645666D7420100000000100020044AC000010B10200040010006461746180000000");
        Assert.True(wave.AsSpan(0, 44).SequenceEqual(header));
        for (var frame = 0; frame < 32; frame++)
        {
            for (var channel = 0; channel < 2; channel++)
            {
                var expected = (short)(((2_416 + frame) * 13 + channel * 997) % 30_000 - 15_000);
                Assert.Equal(expected, BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(44 + frame * 4 + channel * 2)));
            }
        }
        var sampler = Convert.FromHexString(
            "736D706C3C0000000000000000000000945800003C000000000000000000000000000000" +
            "01000000000000000000000000000000030000001B0000000000000007000000");
        Assert.True(wave.AsSpan(172).SequenceEqual(sampler));
        Assert.Equal(original, carrier);
        Assert.Equal(encoded.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        AssertSourceRetired(source, cursor);
        AssertStagesRetired(stagedInput, stagedOutput);
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    /// <summary>An unknown RIFF codec retains large preceding metadata and opaque suffix bytes through the legacy fallback.</summary>
    /// <returns>Completion after the complete staged input is decoded without the ATRAC3+ trim policy.</returns>
    [Fact]
    public async Task LegacyFallbackRetainsBytesBeyondTheHeaderProbe()
    {
        using var directory = new VideoConversionTestDirectory();
        var encoded = BuildLegacyRiff();
        Assert.False(RiffWaveReader.TryRead(encoded.AsSpan(0, RiffWaveReader.HeaderProbeBytes), out _));
        Assert.True(RiffWaveReader.TryRead(encoded, out var layout));
        Assert.Equal(0x1234, layout.FormatTag);
        var decoded = BuildDecodedWave(8_000, 1, 4);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), 997, exposeLength: false);
        using var source = new WavePassThroughTestSource("renamed.bin", () => cursor);
        string? stagedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // The decoder receives the complete carrier, including its deliberately opaque post-data suffix.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            stagedInput = input;
            stagedOutput = output;
            Assert.True(cursor.Closed);
            Assert.Equal(encoded, File.ReadAllBytes(input));
            File.WriteAllBytes(output, decoded);
            error = "";
            return true;
        }

        var result = await At3Decoder.ConvertSourceAsync(source, "fallback", directory.Path, Decode,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, calls);
        Assert.Equal(decoded, await File.ReadAllBytesAsync(Path.Combine(directory.Path, "fallback.wav"),
            TestContext.Current.CancellationToken));
        Assert.Equal(encoded.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        AssertSourceRetired(source, cursor);
        AssertStagesRetired(stagedInput, stagedOutput);
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    /// <summary>A malformed recognized fact window cannot silently fall back or admit the decoder.</summary>
    /// <returns>Completion after the original cursor and private staged input have retired.</returns>
    [Fact]
    public async Task MalformedEstablishedWindowRejectsBeforeDecoderAdmission()
    {
        using var directory = new VideoConversionTestDirectory();
        var encoded = BuildEstablishedProfile();
        BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(80), 0);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("invalid.at3", () => cursor);
        var calls = 0;

        // Records unexpected admission without hiding a failed probe behind decoder output.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            error = "Unexpected AT3 decoder admission.";
            return false;
        }

        var result = await At3Decoder.ConvertSourceAsync(source, "invalid", directory.Path, Decode,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Contains("Malformed ATRAC3+ playback window", result.ErrorMessage);
        Assert.Equal(0, calls);
        AssertSourceRetired(source, cursor);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    /// <summary>Original read and cancellation exceptions retain identity while their cursor closes and earlier output survives.</summary>
    /// <param name="canceled">Whether the injected original read failure carries the request's cancellation token.</param>
    /// <returns>Completion after the exact source failure is observed and its cursor retires.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceReadFailurePreservesIdentityAndToken(bool canceled)
    {
        using var directory = new VideoConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "planned.wav");
        var earlier = BuildDecodedWave(8_000, 1, 4);
        await File.WriteAllBytesAsync(destination, earlier, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Exception expected = canceled
            ? new OperationCanceledException("Original AT3 source cancellation.", cancellation.Token)
            : new IOException("Original AT3 source read failure.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildEstablishedProfile(), false),
            exposeLength: false)
        {
            ReadFailure = expected,
            FailAfterBytes = 14
        };
        using var source = new WavePassThroughTestSource("fault.at3", () => cursor);
        var calls = 0;

        // A source failure occurs before either the profile probe or final decoder can run.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            error = "Unexpected AT3 decoder admission.";
            return false;
        }
        Func<Task> convert = () => At3Decoder.ConvertSourceAsync(source, "planned", directory.Path, Decode,
            cancellation.Token);

        if (canceled)
        {
            var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(convert);
            Assert.Same(expected, actual);
            Assert.Equal(cancellation.Token, actual.CancellationToken);
        }
        else
        {
            Assert.Same(expected, await Assert.ThrowsAsync<IOException>(convert));
        }
        Assert.Equal(0, calls);
        AssertSourceRetired(source, cursor);
        Assert.Equal(earlier, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>A final decoder's partial write cannot replace a completed WAV or leave either staging path alive.</summary>
    /// <returns>Completion after the ordinary decoder failure and both private-path retirements.</returns>
    [Fact]
    public async Task DecoderFailurePreservesExistingDestination()
    {
        using var directory = new VideoConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "planned.wav");
        var earlier = BuildDecodedWave(8_000, 1, 4);
        await File.WriteAllBytesAsync(destination, earlier, TestContext.Current.CancellationToken);
        var encoded = BuildEstablishedProfile();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("failed.at3", () => cursor);
        string? stagedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // Its exact error is asserted because the production bridge also catches callback assertion failures.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            stagedInput = input;
            stagedOutput = output;
            Assert.True(cursor.Closed);
            Assert.Equal(encoded, File.ReadAllBytes(input));
            Assert.Equal(earlier, File.ReadAllBytes(destination));
            File.WriteAllBytes(output, "partial AT3 decoder output"u8.ToArray());
            error = "Controlled AT3 decoder failure.";
            return false;
        }

        var result = await At3Decoder.ConvertSourceAsync(source, "planned", directory.Path, Decode,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal("Controlled AT3 decoder failure.", result.ErrorMessage);
        Assert.Equal(1, calls);
        AssertSourceRetired(source, cursor);
        AssertStagesRetired(stagedInput, stagedOutput);
        Assert.Equal(earlier, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Prepared bytes still take precedence over renamed physical sources in both Core operation entry points.</summary>
    /// <returns>Completion after both operations reject the prepared non-RIFF payload without opening a source.</returns>
    [Fact]
    public async Task PreparedPayloadPrecedesBothCoreSourceRoutes()
    {
        using var directory = new VideoConversionTestDirectory();
        using var source = new WavePassThroughTestSource("missing.at3",
            () => throw new IOException("Prepared AT3 must not open its source."),
            Path.Combine(directory.Path, "missing.at3"));
        byte[] prepared = [1, 2, 3];
        var request = new AudioConversionRequest(source, source.EntryName, "AT3", directory.Path, "renamed")
        {
            Payload = prepared
        };

        var synchronous = AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);
        var asynchronous = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        foreach (var result in new[] { synchronous, asynchronous })
        {
            Assert.False(result.Success);
            Assert.True(result.Skipped);
            Assert.Equal("Not a RIFF/WAVE ATRAC3 container", result.ErrorMessage);
        }
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    /// <summary>Authors one proven-profile stereo carrier with two encoded blocks and a 32-frame inclusive-loop window.</summary>
    /// <returns>Independent RIFF bytes with fact delay 2,048 and output loop frames 3 through 27, played seven times.</returns>
    private static byte[] BuildEstablishedProfile()
    {
        var bytes = new byte[1_652];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1_644);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 52);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), 44_100);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 744);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(36), 34);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(38), 2_048);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 3);
        Convert.FromHexString("BFAA23E958CB7144A119FFFA01E4CE62").CopyTo(bytes, 44);
        "fact"u8.CopyTo(bytes.AsSpan(72));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(76), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(84), 2_048);
        "smpl"u8.CopyTo(bytes.AsSpan(88));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(92), 60);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(108), 60);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(124), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(128), 24);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(140), 2_051);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(144), 2_075);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(152), 7);
        "data"u8.CopyTo(bytes.AsSpan(156));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(160), 1_488);
        bytes.AsSpan(164).Fill(0x3C);
        return bytes;
    }

    /// <summary>Places an unknown RIFF codec beyond the old header probe while preserving an opaque malformed suffix.</summary>
    /// <returns>A complete carrier that the unchanged tolerant whole-byte RIFF fallback can inspect.</returns>
    private static byte[] BuildLegacyRiff()
    {
        var wave = WavePassThroughTestData.Build(32);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset), 0x1234);
        const int metadataLength = RiffWaveReader.HeaderProbeBytes + 8;
        var bytes = new byte[wave.Length + metadataLength + 8];
        wave.AsSpan(0, 12).CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), uint.MaxValue);
        "JUNK"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), metadataLength);
        bytes.AsSpan(20, metadataLength).Fill(0x5A);
        wave.AsSpan(12).CopyTo(bytes.AsSpan(20 + metadataLength));
        return bytes;
    }

    /// <summary>Authors decoder PCM independently from the production header writer, with distinct signed samples per channel.</summary>
    /// <param name="sampleRate">The authored output rate used by strict destination validation.</param>
    /// <param name="channels">The number of interleaved channels.</param>
    /// <param name="frames">The complete decoder capacity or small earlier-output extent.</param>
    /// <returns>A complete little-endian PCM16 WAVE with no crop or sampler metadata applied.</returns>
    private static byte[] BuildDecodedWave(int sampleRate, int channels, int frames)
    {
        var bytes = new byte[44 + frames * channels * 2];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), (uint)(sampleRate * channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), (ushort)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), (uint)(bytes.Length - 44));
        for (var frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                var sample = (short)((frame * 13 + channel * 997) % 30_000 - 15_000);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + (frame * channels + channel) * 2), sample);
            }
        }
        return bytes;
    }

    /// <summary>Checks one closed request cursor while the original source object remains borrowed and unmaterialized.</summary>
    /// <param name="source">The caller-owned source whose opens and compatibility reads are observed.</param>
    /// <param name="cursor">The exact independently owned cursor returned for that request.</param>
    private static void AssertSourceRetired(WavePassThroughTestSource source, WavePassThroughTestStream cursor)
    {
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
    }

    /// <summary>Checks retirement of both observed private paths and the per-request input directory.</summary>
    /// <param name="input">The protected private input captured by the final decoder.</param>
    /// <param name="output">The staged destination captured before validation or trimming.</param>
    private static void AssertStagesRetired(string? input, string? output)
    {
        Assert.NotNull(input);
        Assert.NotNull(output);
        Assert.False(File.Exists(input));
        Assert.False(Directory.Exists(Path.GetDirectoryName(input)));
        Assert.False(File.Exists(output));
    }
}
