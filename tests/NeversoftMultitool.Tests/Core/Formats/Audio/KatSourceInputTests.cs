using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks raw KAT metadata and selected-sample source capture without whole-bank byte-array access.</summary>
public sealed class KatSourceInputTests
{
    private static readonly int[] ExpectedSampleIndices = [1, 3, 4, 5, 6, 7];
    private static readonly string[] ExpectedEncodings =
        ["AICA ADPCM", "PCM 8-bit", "PCM 16-bit", "PCM 16-bit", "12-bit", "PCM 16-bit"];

    /// <summary>Forward-only capture retains sparse identities, all authored encodings and unknown duration information.</summary>
    [Fact]
    public void MetadataCapturePreservesSparseRowsAndNullableFrameCounts()
    {
        var bank = CreateBank(tail: 65_573);
        using var cursor = new LatePlatformAudioTestStream(bank, seekable: false);
        using var source = new WavePassThroughTestSource("original.kat", () => cursor);

        var actual = KatExtractor.EnumerateSamples(source, TestContext.Current.CancellationToken);

        Assert.Equal(KatExtractor.EnumerateSamples(bank), actual);
        Assert.Equal(ExpectedSampleIndices, actual.Select(sample => sample.Index));
        Assert.Equal(ExpectedEncodings, actual.Select(sample => sample.Encoding));
        Assert.Equal(4, actual[0].DecodedFrameCount);
        Assert.Equal(2, actual[1].DecodedFrameCount);
        Assert.Null(actual[4].DecodedFrameCount);
        Assert.Equal(bank.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(0, cursor.MetadataReads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Each supported encoding preserves the exact selected name, authored rate, channels and legacy PCM bytes.</summary>
    /// <param name="index">The original zero-based sparse sample identity.</param>
    /// <param name="rate">The independently authored sample rate.</param>
    /// <param name="frames">The expected PCM frame count.</param>
    [Theory]
    [InlineData(1, 11025, 4)]
    [InlineData(3, 22050, 2)]
    [InlineData(4, 32000, 1)]
    [InlineData(5, 44100, 1)]
    public void SingleCaptureClosesOriginalBeforeWritingAndPreservesEncoding(int index, int rate, int frames)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        var expectedDirectory = Path.Combine(output.Path, "expected");
        var actualDirectory = Path.Combine(output.Path, "actual");
        var expected = KatExtractor.ExtractSingleToWav(bank, "planned", index, expectedDirectory);
        Assert.NotNull(expected);
        using var cursor = new LatePlatformAudioTestStream(bank, seekable: false)
        {
            BeforeClose = () => Assert.False(Directory.Exists(actualDirectory))
        };
        using var source = new WavePassThroughTestSource("original.kat", () => cursor);

        var actual = KatExtractor.ExtractSingleSourceToWav(source, "planned", index, actualDirectory,
            TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(actualDirectory, $"planned_{index:D3}.wav"), actual);
        Assert.NotNull(actual);
        var wav = File.ReadAllBytes(actual);
        Assert.Equal(File.ReadAllBytes(expected), wav);
        Assert.Equal(rate, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));
        Assert.Equal(frames * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(0, cursor.MetadataReads);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Empty, zero-rate, unsupported, silent and out-of-range entries keep the original null result without output.</summary>
    /// <param name="index">The original empty, unsupported, silent or invalid sample identity.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(99)]
    public void SkippedSamplesKeepLegacyNullAndDoNotCreateOutput(int index)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        using var cursor = new LatePlatformAudioTestStream(bank, seekable: false);
        using var source = new WavePassThroughTestSource("original.kat", () => cursor);

        Assert.Null(KatExtractor.ExtractSingleToWav(bank, "planned", index, output.Path));
        Assert.Null(KatExtractor.ExtractSingleSourceToWav(source, "planned", index, output.Path,
            TestContext.Current.CancellationToken));

        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Malformed headers, table overflow and selected truncated data keep legacy empty and null outcomes.</summary>
    [Fact]
    public void MalformedInputKeepsLegacyResultsAfterSuccessfulSourceRetirement()
    {
        using var output = new AudioConversionTestDirectory();
        foreach (var bank in new[] { "bad"u8.ToArray(), BitConverter.GetBytes(0x40000000u), CreateBank()[..^3] })
        {
            using var metadataCursor = new LatePlatformAudioTestStream(bank, seekable: false);
            using var metadataSource = new WavePassThroughTestSource("malformed.kat", () => metadataCursor);
            Assert.Equal(KatExtractor.EnumerateSamples(bank),
                KatExtractor.EnumerateSamples(metadataSource, TestContext.Current.CancellationToken));
            Assert.True(metadataCursor.Closed);

            using var sampleCursor = new LatePlatformAudioTestStream(bank, seekable: false);
            using var sampleSource = new WavePassThroughTestSource("malformed.kat", () => sampleCursor);
            Assert.Equal(KatExtractor.ExtractSingleToWav(bank, "planned", 7, output.Path),
                KatExtractor.ExtractSingleSourceToWav(sampleSource, "planned", 7, output.Path,
                    TestContext.Current.CancellationToken));
            Assert.True(sampleCursor.Closed);
        }
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Read and independent close failures preserve their original identities outside decoder normalization.</summary>
    /// <param name="metadata">Whether metadata or selected-sample source admission is exercised.</param>
    /// <param name="closeFails">Whether cursor closure also raises its original exception.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ReadFailurePreservesOriginalClosePriority(bool metadata, bool closeFails)
    {
        using var output = new AudioConversionTestDirectory();
        var readFailure = new IOException("Original KAT capture read failed.");
        var closeFailure = new IOException("Original KAT capture close failed.");
        using var cursor = new BinkProbeTestStream(new byte[4], 9, maximumRead: 4, seekable: false)
        {
            FailAfterBytes = 4,
            ReadFailure = readFailure,
            CloseFailure = closeFails ? closeFailure : null
        };
        using var source = new WavePassThroughTestSource("broken.kat", () => cursor);

        var actual = Assert.Throws<IOException>(() => InvokeSource(metadata, source, output.Path,
            TestContext.Current.CancellationToken));

        Assert.Same(closeFails ? closeFailure : readFailure, actual);
        if (closeFails)
        {
            Assert.Same(readFailure, actual.Data["AudioSourceInput.InputPreparationFailure"]);
            Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
        }
        Assert.True(cursor.ReadFailureRaised);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>A still-open original cursor prevents metadata or output admission and remains owned for an explicit retry.</summary>
    /// <param name="metadata">Whether metadata or selected-sample source admission is exercised.</param>
    /// <returns>Completion after retrying the retained original cursor.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloseFailureBlocksAdmissionAndRetainsRetryableOwner(bool metadata)
    {
        using var output = new AudioConversionTestDirectory();
        var failure = new IOException("Original KAT cursor remains open.");
        using var cursor = new LatePlatformAudioTestStream(CreateBank(), seekable: false)
        {
            CloseFailure = failure,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("complete.kat", () => cursor);

        var actual = Assert.Throws<IOException>(() => InvokeSource(metadata, source, output.Path,
            TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
    }

    /// <summary>Pre-cancellation retains the original token and rejects both source routes before opening input.</summary>
    [Fact]
    public void PreCancellationRetainsTokenWithoutOpening()
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        foreach (var metadata in new[] { false, true })
        {
            using var source = new WavePassThroughTestSource("cancel.kat", () =>
                throw new InvalidOperationException("Canceled KAT input must not open."));
            var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
                InvokeSource(metadata, source, output.Path, cancellation.Token));
            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.Equal(0, source.Opens);
            Assert.Equal(0, source.Reads);
        }
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Cancellation during bounded capture retires the original cursor before either route can publish output.</summary>
    [Fact]
    public void CaptureCancellationRetainsTokenAndClosesBothRoutes()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank(tail: 65_573);
        foreach (var metadata in new[] { false, true })
        {
            using var cancellation = new CancellationTokenSource();
            using var cursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 4096, seekable: false);
            cursor.AfterRead = _ => cancellation.Cancel();
            using var source = new WavePassThroughTestSource("cancel.kat", () => cursor);

            var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
                InvokeSource(metadata, source, output.Path, cancellation.Token));

            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.InRange(cursor.BytesRead, 1, bank.Length - 1);
            Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
            Assert.True(cursor.Closed);
            Assert.Equal(1, cursor.DisposeCount);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Checks App wiring only: bank parents return before temporary output or any file/sample conversion.</summary>
    [Fact]
    public void BankParentPreviewWiringReturnsBeforeInputOrOutputAdmission()
    {
        var source = ReadOperationsSource();
        var start = source.IndexOf("public static string? ConvertForPreview(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var preview = source[start..end];
        const string guard =
            "if (item is AudioFileEntry { AudioFormat: \"VAB\" or \"KAT\" } or AudioFileEntry { GbcWaveCatalog: not null })\n        {\n            return null;";
        var guardIndex = preview.IndexOf(guard, StringComparison.Ordinal);
        Assert.True(guardIndex >= 0);
        var admissionIndex = preview.IndexOf("var conversionDir =", StringComparison.Ordinal);
        Assert.True(admissionIndex > guardIndex);
        var prefix = preview[..admissionIndex];
        Assert.DoesNotContain("ReadBytes(", prefix);
        Assert.DoesNotContain("OpenRead(", prefix);
        Assert.DoesNotContain("Directory.CreateDirectory(", prefix);
        Assert.DoesNotContain("ConvertFilePreview(", prefix);
        Assert.DoesNotContain("ConvertSamplePreview(", prefix);
    }

    /// <summary>Authors a sparse original table covering supported, unknown, zero-rate, silent and empty samples.</summary>
    /// <param name="tail">Unused trailing bytes that original source capture must still consume.</param>
    /// <returns>The complete fixed-entry bank with literal sample data and independently authored rates.</returns>
    private static byte[] CreateBank(int tail = 0)
    {
        (uint Bits, uint Rate, byte[] Data)[] entries =
        [
            (16, 22050, []), (4, 11025, [0x34, 0x12]), (16, 0, [0x56, 0x78]),
            (8, 22050, [0x34, 0x12]), (16, 32000, [0x34, 0x12]), (0, 44100, [0x78, 0x56]),
            (12, 16000, [0x34, 0x12]), (16, 22050, [0, 0]), (16, 22050, [])
        ];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((uint)entries.Length);
        var offset = (uint)(4 + entries.Length * 44);
        foreach (var entry in entries)
        {
            writer.Write(0u);
            writer.Write(offset);
            writer.Write((uint)entry.Data.Length);
            writer.Write(entry.Rate);
            writer.Write(0u);
            writer.Write(entry.Bits);
            writer.Write(0u);
            writer.Write(new byte[16]);
            offset += (uint)entry.Data.Length;
        }
        foreach (var entry in entries)
        {
            writer.Write(entry.Data);
        }
        writer.Write(new byte[tail]);
        return stream.ToArray();
    }

    /// <summary>Invokes metadata or selected-sample capture with the same original source and token.</summary>
    /// <param name="metadata">Selects the metadata route instead of sample extraction.</param>
    /// <param name="source">The borrowed original asset.</param>
    /// <param name="output">The existing output destination.</param>
    /// <param name="token">The token whose original identity must survive cancellation.</param>
    /// <returns>The unchanged metadata or sample-path result.</returns>
    private static object? InvokeSource(bool metadata, AssetSource source, string output, CancellationToken token) =>
        metadata
            ? KatExtractor.EnumerateSamples(source, token)
            : KatExtractor.ExtractSingleSourceToWav(source, "planned", 1, output, token);

    /// <summary>Reads the actual App source for the explicitly structural parent-preview wiring check.</summary>
    /// <returns>The checked-out operations source with normalized line endings.</returns>
    /// <exception cref="DirectoryNotFoundException">The test is not running beneath a source checkout.</exception>
    private static string ReadOperationsSource()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return File.ReadAllText(Path.Combine(directory.FullName, "src", "NeversoftMultitool", "App", "Tabs",
                    "AudioConverterTabOperations.cs")).Replace("\r\n", "\n", StringComparison.Ordinal);
            }
        }
        throw new DirectoryNotFoundException("Source checkout root was not found.");
    }
}
