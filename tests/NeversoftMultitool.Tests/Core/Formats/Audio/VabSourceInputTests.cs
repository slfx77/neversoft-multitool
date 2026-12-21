using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks VAB source capture, borrowed ownership and established sample output behavior.</summary>
public sealed class VabSourceInputTests
{
    private static readonly int[] ExpectedSampleIndices = [1, 3];
    private static readonly string[] ExpectedBatchNames = ["001.wav", "003.wav"];

    /// <summary>Forward-only metadata capture retains exact sample identities without whole-payload source access.</summary>
    [Fact]
    public void ForwardEnumerationPreservesSamplesAndUsesBoundedReads()
    {
        var bank = SfxTestBuilder.CreateVab([16, 0, 48]);
        bank[bank.Length - 48 + 17] = SpuAdpcm.FlagEnd;
        var expected = VabExtractor.EnumerateSamples(bank);
        var encoded = bank.Concat(new byte[65_573]).ToArray();
        using var cursor = new LatePlatformAudioTestStream(encoded, seekable: false);
        using var source = new WavePassThroughTestSource("original.vab", () => cursor);

        var actual = VabExtractor.EnumerateSamples(source, TestContext.Current.CancellationToken);

        Assert.Equal(expected, actual);
        Assert.Equal(ExpectedSampleIndices, actual.Select(sample => sample.Index));
        Assert.Equal(2L * SpuAdpcm.SamplesPerBlock, actual[1].DecodedFrameCount);
        Assert.Equal(encoded.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(0, cursor.MetadataReads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Source extraction preserves sparse names, authored Auto rates and explicit/default rates byte for byte.</summary>
    /// <param name="automatic">Whether authored tone rates or the unchanged batch default must be used.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BatchCaptureClosesOriginalBeforeOutputAndPreservesRates(bool automatic)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        var expectedDirectory = Path.Combine(output.Path, "expected");
        var actualDirectory = Path.Combine(output.Path, "actual");
        var expected = VabExtractor.ExtractToWav(bank, "planned", expectedDirectory,
            automatic ? 0 : VabExtractor.DefaultSampleRate);
        Assert.True(expected.Success, expected.ErrorMessage);
        using var cursor = new LatePlatformAudioTestStream(bank, seekable: false)
        {
            BeforeClose = () => Assert.False(Directory.Exists(actualDirectory))
        };
        using var source = new WavePassThroughTestSource("original.vab", () => cursor);

        var actual = automatic
            ? VabExtractor.ExtractSourceToWav(source, "planned", actualDirectory, 0,
                TestContext.Current.CancellationToken)
            : VabExtractor.ExtractSourceToWav(source, "planned", actualDirectory,
                cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(2, actual.SamplesWritten);
        var files = Directory.GetFiles(Path.Combine(actualDirectory, "planned")).Order().ToArray();
        Assert.Equal(ExpectedBatchNames, files.Select(Path.GetFileName));
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            Assert.Equal(File.ReadAllBytes(Path.Combine(expectedDirectory, "planned", name)), File.ReadAllBytes(file));
            var authoredRate = name == "001.wav" ? 44100 : 22050;
            Assert.Equal(automatic ? authoredRate : VabExtractor.DefaultSampleRate,
                ReadWaveRate(file));
        }
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(2, false)]
    [InlineData(0, false)]
    public void SelectedBankOutputKeepsOriginalMemberNamesAndRejectsInvalidSelection(int index, bool valid)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        var expectedDirectory = Path.Combine(output.Path, "expected");
        var actualDirectory = Path.Combine(output.Path, "selected");
        Assert.True(VabExtractor.ExtractToWav(bank, "planned", expectedDirectory, 22050).Success);
        using var cursor = new LatePlatformAudioTestStream(bank, seekable: false)
        {
            BeforeClose = () => Assert.False(Directory.Exists(actualDirectory))
        };
        using var source = new WavePassThroughTestSource("original.vab", () => cursor);
        var selection = new HashSet<VabMemberIdentity>();
        if (index > 0) selection.Add(new VabMemberIdentity(index));

        var result = VabExtractor.ExtractSelectedSourceToWav(source, "planned", actualDirectory, 22050,
            selection, TestContext.Current.CancellationToken);

        Assert.Equal(valid, result.Success);
        Assert.Equal(valid ? 1 : 0, result.SamplesWritten);
        if (valid)
        {
            var path = Assert.Single(Directory.GetFiles(actualDirectory, "*.wav", SearchOption.AllDirectories));
            Assert.Equal(Path.Combine(actualDirectory, "planned", "003.wav"), path);
            Assert.Equal(File.ReadAllBytes(Path.Combine(expectedDirectory, "planned", "003.wav")), File.ReadAllBytes(path));
            Assert.Equal(22050, ReadWaveRate(path));
        }
        else
        {
            Assert.False(Directory.Exists(actualDirectory));
        }

        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
    }

    [Fact]
    public void SelectedBankSkipsAValidPartialAdpcmBlockLikeWholeBankExport()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = SfxTestBuilder.CreateVab([8, 16]);
        var expectedDirectory = Path.Combine(output.Path, "whole");
        var actualDirectory = Path.Combine(output.Path, "selected");
        var expected = VabExtractor.ExtractToWav(bank, "planned", expectedDirectory, 22050);
        Assert.True(expected.Success, expected.ErrorMessage);
        Assert.Equal(1, expected.SamplesWritten);
        using var cursor = new LatePlatformAudioTestStream(bank, seekable: false);
        using var source = new WavePassThroughTestSource("original.vab", () => cursor);
        var selection = new HashSet<VabMemberIdentity> { new(1), new(2) };

        var actual = VabExtractor.ExtractSelectedSourceToWav(source, "planned", actualDirectory, 22050,
            selection, TestContext.Current.CancellationToken);

        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, actual.SamplesWritten);
        var path = Assert.Single(Directory.GetFiles(actualDirectory, "*.wav", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(actualDirectory, "planned", "002.wav"), path);
        Assert.Equal(File.ReadAllBytes(Path.Combine(expectedDirectory, "planned", "002.wav")), File.ReadAllBytes(path));
    }

    /// <summary>Selected sparse samples keep the existing flat filename and Auto or explicit sample rate.</summary>
    [Fact]
    public void SingleCapturePreservesSelectedSampleBytesAndFilename()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        foreach (var rate in new[] { 0, 11_025, 22_050, 32_000, 44_100 })
        {
            var expectedDirectory = Path.Combine(output.Path, "expected-" + rate);
            var actualDirectory = Path.Combine(output.Path, "actual-" + rate);
            var expected = VabExtractor.ExtractSingleToWav(bank, "planned", 3, expectedDirectory, rate);
            Assert.NotNull(expected);
            using var cursor = new LatePlatformAudioTestStream(bank, seekable: false)
            {
                BeforeClose = () => Assert.False(Directory.Exists(actualDirectory))
            };
            using var source = new WavePassThroughTestSource("original.vab", () => cursor);

            var actual = VabExtractor.ExtractSingleSourceToWav(source, "planned", 3, actualDirectory, rate,
                TestContext.Current.CancellationToken);

            Assert.NotNull(actual);
            Assert.Equal(Path.Combine(actualDirectory, "planned_003.wav"), actual);
            Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
            Assert.Equal(rate == 0 ? 22050 : rate, ReadWaveRate(actual));
            Assert.True(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
    }

    /// <summary>Malformed decoder input retains the existing empty, error and null contracts after successful source retirement.</summary>
    [Fact]
    public void MalformedInputKeepsLegacyDecoderResultsWithoutOutput()
    {
        using var output = new AudioConversionTestDirectory();
        foreach (var bank in new[] { "bad"u8.ToArray(), CreateBank()[..^16] })
        {
            var expected = VabExtractor.ExtractToWav(bank, "planned", output.Path);
            using var batchCursor = new LatePlatformAudioTestStream(bank, seekable: false);
            using var batchSource = new WavePassThroughTestSource("malformed.vab", () => batchCursor);
            var actual = VabExtractor.ExtractSourceToWav(batchSource, "planned", output.Path,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(actual.Success);
            Assert.Equal(expected.ErrorMessage, actual.ErrorMessage);
            Assert.Equal(0, actual.SamplesWritten);
            Assert.True(batchCursor.Closed);

            using var singleCursor = new LatePlatformAudioTestStream(bank, seekable: false);
            using var singleSource = new WavePassThroughTestSource("malformed.vab", () => singleCursor);
            Assert.Null(VabExtractor.ExtractSingleSourceToWav(singleSource, "planned", 3, output.Path,
                cancellationToken: TestContext.Current.CancellationToken));
            Assert.True(singleCursor.Closed);

            using var metadataCursor = new LatePlatformAudioTestStream(bank, seekable: false);
            using var metadataSource = new WavePassThroughTestSource("malformed.vab", () => metadataCursor);
            Assert.Equal(VabExtractor.EnumerateSamples(bank),
                VabExtractor.EnumerateSamples(metadataSource, TestContext.Current.CancellationToken));
            Assert.True(metadataCursor.Closed);
        }
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.False(Directory.Exists(Path.Combine(output.Path, "planned")));
    }

    /// <summary>Capture errors escape decoder normalization, preserving original close priority and the earlier read failure.</summary>
    /// <param name="closeFails">Whether original input closure independently fails after capture.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadAndCloseFailuresRemainOriginalAndPrecedeDecoderAdmission(bool closeFails)
    {
        using var output = new AudioConversionTestDirectory();
        var readFailure = new IOException("Original VAB capture read failed.");
        var closeFailure = new IOException("Original VAB capture close failed.");
        using var cursor = new BinkProbeTestStream("bad"u8.ToArray(), 9, maximumRead: 3, seekable: false)
        {
            FailAfterBytes = 3,
            ReadFailure = readFailure,
            CloseFailure = closeFails ? closeFailure : null
        };
        using var source = new WavePassThroughTestSource("broken.vab", () => cursor);

        var actual = Assert.Throws<IOException>(() => VabExtractor.ExtractSourceToWav(source, "planned", output.Path,
            cancellationToken: TestContext.Current.CancellationToken));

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

    /// <summary>A failed original close blocks output and retains the exact cursor for an explicit cleanup retry.</summary>
    /// <returns>Completion after retrying the retained original cursor.</returns>
    [Fact]
    public async Task CloseFailureBlocksOutputAndRetainsRetryableOwner()
    {
        using var output = new AudioConversionTestDirectory();
        var failure = new IOException("Original VAB cursor remains open.");
        using var cursor = new LatePlatformAudioTestStream(CreateBank(), seekable: false)
        {
            CloseFailure = failure,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("complete.vab", () => cursor);

        var actual = Assert.Throws<IOException>(() => VabExtractor.ExtractSingleSourceToWav(source, "planned", 1,
            output.Path, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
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

    /// <summary>Pre-cancellation reaches all source entry points before opening their original asset or admitting output.</summary>
    [Fact]
    public void PreCanceledSourceRoutesRetainExactTokenWithoutOpening()
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        foreach (var route in new[] { "metadata", "batch", "single" })
        {
            using var source = new WavePassThroughTestSource("cancel.vab", () =>
                throw new InvalidOperationException("Canceled capture must not open its input."));

            var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
                InvokeSource(route, source, output.Path, cancellation.Token));

            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.Equal(0, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>The existing signed archive-entry ceiling rejects all source APIs before any original cursor is opened.</summary>
    [Fact]
    public void OversizedArchiveEntryRejectsBeforeOpeningOrPublishing()
    {
        using var output = new AudioConversionTestDirectory();
        using var archive = new VabOversizedArchiveTestSource();
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var source = new ArchiveAssetSource(backend, Assert.Single(archive.Entries));
        foreach (var route in new[] { "metadata", "batch", "single" })
        {
            var actual = Assert.Throws<InvalidDataException>(() =>
                InvokeSource(route, source, output.Path, TestContext.Current.CancellationToken));
            Assert.Contains("2 GB per-entry limit", actual.Message, StringComparison.Ordinal);
        }
        Assert.Equal(0, archive.Opens);
        Assert.Equal(0, archive.Reads);
        Assert.False(archive.Disposed);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Cancellation during bounded forward capture closes the original cursor and never reaches sample publication.</summary>
    [Fact]
    public void CaptureCancellationRetainsExactTokenAndRetiresEverySourceRoute()
    {
        using var output = new AudioConversionTestDirectory();
        var encoded = CreateBank().Concat(new byte[65_573]).ToArray();
        foreach (var route in new[] { "metadata", "batch", "single" })
        {
            using var cancellation = new CancellationTokenSource();
            using var cursor = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 4096, seekable: false);
            cursor.AfterRead = _ => cancellation.Cancel();
            using var source = new WavePassThroughTestSource("cancel.vab", () => cursor);

            var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
                InvokeSource(route, source, output.Path, cancellation.Token));

            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.InRange(cursor.BytesRead, 1, encoded.Length - 1);
            Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
            Assert.True(cursor.Closed);
            Assert.Equal(1, cursor.DisposeCount);
            Assert.Equal(1, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.False(Directory.Exists(Path.Combine(output.Path, "planned")));
    }

    /// <summary>Prepared operation payloads win over unavailable original sources in both existing dispatch entry points.</summary>
    /// <returns>Completion after synchronous and asynchronous prepared-payload conversion.</returns>
    [Fact]
    public async Task ExplicitOperationPayloadWinsWithoutSourceAccess()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        var original = bank.ToArray();
        foreach (var asynchronous in new[] { false, true })
        {
            using var source = new WavePassThroughTestSource("original.vab", () =>
                throw new InvalidOperationException("Prepared VAB must not open its source."));
            var request = new AudioConversionRequest(source, source.EntryName, "VAB", output.Path,
                asynchronous ? "async" : "sync", 0) { Payload = bank };

            var result = asynchronous
                ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
                : AudioConversionOperations.Execute(request, TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(2, result.SamplesWritten);
            Assert.Equal(44100, ReadWaveRate(Path.Combine(output.Path, request.OutputStem, "001.wav")));
            Assert.Equal(22050, ReadWaveRate(Path.Combine(output.Path, request.OutputStem, "003.wav")));
            Assert.Equal(0, source.Opens);
            Assert.Equal(0, source.Reads);
            Assert.False(source.Disposed);
        }
        Assert.Equal(original, bank);
    }

    /// <summary>Replacing the source's next-open factory cannot change the already captured original handle.</summary>
    /// <returns>Completion after conversion through the actual operation dispatcher.</returns>
    [Fact]
    public async Task SourceReplacementCannotReopenOrReplaceAdmittedInput()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        using var original = new BinkProbeTestStream(bank, bank.Length, maximumRead: 17, seekable: false);
        using var replacement = new LatePlatformAudioTestStream("bad"u8.ToArray(), seekable: false);
        var replaced = false;
        original.AfterRead = _ => replaced = true;
        using var source = new WavePassThroughTestSource("same-name.vab", () => replaced ? replacement : original);

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, source.EntryName, "VAB", output.Path, "planned", 0),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.SamplesWritten);
        Assert.True(replaced);
        Assert.True(original.Closed);
        Assert.Equal(bank.Length, original.BytesRead);
        Assert.Equal(0, replacement.BytesRead);
        Assert.False(replacement.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(44100, ReadWaveRate(Path.Combine(output.Path, "planned", "001.wav")));
        Assert.Equal(22050, ReadWaveRate(Path.Combine(output.Path, "planned", "003.wav")));
    }

    /// <summary>Authors two distinct tone rates separated by an empty VAG slot without changing the common fixture builder.</summary>
    /// <returns>A small valid VAB whose first and third samples resolve to 44100 and 22050 Hz.</returns>
    private static byte[] CreateBank()
    {
        var bank = SfxTestBuilder.CreateVab([16, 0, 32]);
        const int toneTableOffset = 0x20 + 128 * 16;
        bank[toneTableOffset + 2 * 32 + 4] = 72;
        return bank;
    }

    /// <summary>Invokes each existing source API with one original token and a common output plan.</summary>
    /// <param name="route">The source entry point under test.</param>
    /// <param name="source">The borrowed original asset.</param>
    /// <param name="output">The test's existing output root.</param>
    /// <param name="token">The original cancellation token whose identity must survive.</param>
    /// <returns>The unmodified source API result.</returns>
    private static object? InvokeSource(string route, AssetSource source, string output,
        CancellationToken token) => route switch
    {
        "metadata" => VabExtractor.EnumerateSamples(source, token),
        "batch" => VabExtractor.ExtractSourceToWav(source, "planned", output, cancellationToken: token),
        "single" => VabExtractor.ExtractSingleSourceToWav(source, "planned", 1, output, cancellationToken: token),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    /// <summary>Reads the independently specified PCM rate field from a completed WAV header.</summary>
    /// <param name="path">The already published test output.</param>
    /// <returns>The little-endian rate stored at the standard RIFF/WAVE PCM offset.</returns>
    private static int ReadWaveRate(string path) => BinaryPrimitives.ReadInt32LittleEndian(File.ReadAllBytes(path).AsSpan(24, 4));
}
