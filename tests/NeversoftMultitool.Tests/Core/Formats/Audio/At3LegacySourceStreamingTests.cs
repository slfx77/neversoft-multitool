using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks bounded legacy RIFF metadata through the actual owning AT3 source conversion route.</summary>
public sealed class At3LegacySourceStreamingTests
{
    /// <summary>Late metadata, duplicate formats and clamped data preserve the final authored layout and original carrier.</summary>
    /// <param name="seekable">Whether the original fragmented source exposes its extent.</param>
    /// <param name="repeatedFormat">Whether an earlier conflicting format and oversized data declaration are present.</param>
    /// <returns>Completion after strict output publication and source-input retirement.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task LegacyMetadataBeyondPrefixPreservesCarrierAndAuthoredLayout(bool seekable, bool repeatedFormat)
    {
        using var directory = new VideoConversionTestDirectory();
        var encoded = BuildCarrier(RiffWaveReader.HeaderProbeBytes + 1, repeatedFormat);
        var fingerprint = SHA256.HashData(encoded);
        Assert.False(RiffWaveReader.TryRead(encoded.AsSpan(0, RiffWaveReader.HeaderProbeBytes), out _));
        Assert.True(RiffWaveReader.TryRead(encoded, out var layout));
        Assert.Equal(0x1234, layout.FormatTag);
        Assert.Equal(8_000, layout.SampleRate);
        Assert.Equal(1, layout.Channels);
        Assert.Equal(repeatedFormat ? 53 : 32, layout.DataLength);
        var decoded = BuildDecodedWave();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), 997, seekable);
        using var source = new WavePassThroughTestSource("opaque.bin", () => cursor);
        string? preparedInput = null;
        string? preparedOutput = null;
        var calls = 0;

        // Only final codec decoding is substituted; production owns staging, layout admission and publication.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            preparedInput = input;
            preparedOutput = output;
            Assert.True(cursor.Closed);
            using (var staged = File.OpenRead(input))
            {
                Assert.Equal(encoded.Length, staged.Length);
                Assert.Equal(fingerprint, SHA256.HashData(staged));
            }
            File.WriteAllBytes(output, decoded);
            error = "";
            return true;
        }

        var result = await At3Decoder.ConvertSourceAsync(source, "planned", directory.Path, Decode,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(1, calls);
        Assert.Equal(decoded, await File.ReadAllBytesAsync(Path.Combine(directory.Path, "planned.wav"),
            TestContext.Current.CancellationToken));
        Assert.Equal(fingerprint, SHA256.HashData(encoded));
        Assert.Equal(encoded.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.NotNull(preparedInput);
        Assert.NotNull(preparedOutput);
        Assert.False(File.Exists(preparedInput));
        Assert.False(File.Exists(preparedOutput));
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    /// <summary>Legacy discriminators and invalid layouts retain their existing skipped-versus-failed result boundary.</summary>
    /// <param name="defect">Zero changes RIFF magic, one clears its rate, and two overruns the leading unknown chunk.</param>
    /// <returns>Completion after refusing decoder admission and retiring the source cursor.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task InvalidLegacyInputDoesNotDecodeOrPublish(int defect)
    {
        using var directory = new VideoConversionTestDirectory();
        const int metadataBytes = RiffWaveReader.HeaderProbeBytes + 1;
        var encoded = BuildCarrier(metadataBytes, repeatedFormat: false);
        if (defect == 0)
        {
            encoded[0] = 0;
        }
        else if (defect == 1)
        {
            var shift = 8 + metadataBytes + (metadataBytes & 1);
            BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(shift + WavePassThroughTestData.FormatOffset + 4), 0);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(16), uint.MaxValue);
        }
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), 997, exposeLength: false);
        using var source = new WavePassThroughTestSource("invalid.at3", () => cursor);
        var calls = 0;

        // A malformed input must be refused by production metadata before reaching this decoder seam.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            error = "Unexpected decoder admission.";
            return false;
        }

        var result = await At3Decoder.ConvertSourceAsync(source, "invalid", directory.Path, Decode,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(defect == 0, result.Skipped);
        Assert.Equal(defect == 0
            ? "Not a RIFF/WAVE ATRAC3 container"
            : "RIFF/WAVE ATRAC container has no valid authored sample rate, channel count, or audio data",
            result.ErrorMessage);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(0, calls);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>A warmed actual source conversion does not allocate an encoded array during legacy metadata admission.</summary>
    /// <returns>Completion after a small warmup and one bounded one-MiB-metadata conversion.</returns>
    [Fact]
    public async Task LegacyMetadataAllocationDoesNotScaleWithEncodedCarrier()
    {
        using var directory = new VideoConversionTestDirectory();
        var decoded = BuildDecodedWave();
        for (var pass = 0; pass < 2; pass++)
        {
            var encoded = BuildCarrier(pass == 0 ? 16 : 1024 * 1024, repeatedFormat: false);
            using var cursor = new AudioRetirementTestStream(encoded);
            using var source = new WavePassThroughTestSource("bounded.at3", () => cursor);
            long beforeMetadata = 0;
            var closingThread = 0;
            cursor.BeforeClose = () =>
            {
                closingThread = Environment.CurrentManagedThreadId;
                beforeMetadata = GC.GetAllocatedBytesForCurrentThread();
            };
            long metadataAllocation = -1;
            var decodingThread = 0;
            var calls = 0;

            // The owner closes synchronously before the synchronous metadata/publication segment.
            // Measure only that same-thread segment; source staging and fixture arrays are outside it.
            bool Decode(string input, string output, out string error, CancellationToken token)
            {
                decodingThread = Environment.CurrentManagedThreadId;
                metadataAllocation = GC.GetAllocatedBytesForCurrentThread() - beforeMetadata;
                token.ThrowIfCancellationRequested();
                calls++;
                Assert.True(cursor.Closed);
                File.WriteAllBytes(output, decoded);
                error = "";
                return true;
            }

            var result = await At3Decoder.ConvertSourceAsync(source, "pass" + pass, directory.Path, Decode,
                TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.SamplesWritten);
            Assert.Equal(1, calls);
            Assert.Equal(closingThread, decodingThread);
            if (pass == 1)
            {
                Assert.InRange(metadataAllocation, 0, 512 * 1024);
            }
            Assert.True(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        Assert.Equal(2, Directory.GetFiles(directory.Path).Length);
    }

    /// <summary>Original source failures retain their identity outside ordinary malformed-container normalization.</summary>
    /// <param name="invalidData">Selects an original InvalidDataException instead of an IOException.</param>
    /// <returns>Completion after the original source cursor retires without publishing.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalReadFailureRemainsTheSameException(bool invalidData)
    {
        using var directory = new VideoConversionTestDirectory();
        Exception expected = invalidData ? new InvalidDataException("original input") : new IOException("original input");
        using var cursor = new AudioRetirementTestStream(BuildCarrier(16, false)) { ReadFailure = expected };
        using var source = new WavePassThroughTestSource("failure.at3", () => cursor);

        var actual = await Assert.ThrowsAsync(expected.GetType(), () => At3Decoder.ConvertSourceAsync(
            source, "failure", directory.Path, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>Cancellation during fragmented capture retains the exact token and retires the source without output.</summary>
    /// <returns>Completion after observing the original cancellation.</returns>
    [Fact]
    public async Task CaptureCancellationRetainsTokenAndBorrowedSource()
    {
        using var directory = new VideoConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildCarrier(8193, false), false), 997,
            exposeLength: false) { AfterRead = _ => cancellation.Cancel() };
        using var source = new WavePassThroughTestSource("canceled.at3", () => cursor);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => At3Decoder.ConvertSourceAsync(
            source, "canceled", directory.Path, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>Builds an unknown RIFF codec with padded leading metadata and the maintained literal PCM carrier structure.</summary>
    /// <param name="metadataBytes">The bounded leading JUNK payload length.</param>
    /// <param name="repeatedFormat">Adds an earlier conflicting format and clamps the final data declaration to actual EOF.</param>
    /// <returns>A new carrier containing original opaque trailing bytes and a deliberately unreliable RIFF size.</returns>
    private static byte[] BuildCarrier(int metadataBytes, bool repeatedFormat)
    {
        var wave = WavePassThroughTestData.Build(32);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset), 0x1234);
        var paddedMetadata = metadataBytes + (metadataBytes & 1);
        var shift = 8 + paddedMetadata + (repeatedFormat ? 24 : 0);
        var carrier = new byte[wave.Length + shift];
        wave.AsSpan(0, 12).CopyTo(carrier);
        BinaryPrimitives.WriteUInt32LittleEndian(carrier.AsSpan(4), uint.MaxValue);
        "JUNK"u8.CopyTo(carrier.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(carrier.AsSpan(16), (uint)metadataBytes);
        carrier.AsSpan(20, metadataBytes).Fill(0x5A);
        if (repeatedFormat)
        {
            var firstFormat = carrier.AsSpan(20 + paddedMetadata, 24);
            wave.AsSpan(24, 24).CopyTo(firstFormat);
            BinaryPrimitives.WriteUInt16LittleEndian(firstFormat[8..], 0x4321);
            BinaryPrimitives.WriteUInt16LittleEndian(firstFormat[10..], 2);
            BinaryPrimitives.WriteUInt32LittleEndian(firstFormat[12..], 48_000);
        }
        wave.AsSpan(12).CopyTo(carrier.AsSpan(12 + shift));
        if (repeatedFormat)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(carrier.AsSpan(shift + WavePassThroughTestData.DataSizeOffset), uint.MaxValue);
        }
        return carrier;
    }

    /// <summary>Provides four literal mono 8-kHz PCM16 samples, independently of the production WAVE writer.</summary>
    /// <returns>A complete 52-byte PCM16 WAVE used only at the final decoder seam.</returns>
    private static byte[] BuildDecodedWave()
        => Convert.FromHexString("524946462C00000057415645666D74201000000001000100401F0000803E00000200100064617461080000000100020003000400");
}
