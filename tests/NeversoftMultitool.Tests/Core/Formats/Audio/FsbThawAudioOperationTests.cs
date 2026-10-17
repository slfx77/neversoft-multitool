using System.Text.Json;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks actual FSB3 and THAW registrations without decoding synthetic compressed payloads.</summary>
/// <param name="paths">The existing fixture root used only for two explicitly selected real streams.</param>
public sealed class FsbThawAudioOperationTests(TestPaths paths)
{
    /// <summary>Prepared FSB bytes retain precedence over a missing physical source for whole-bank and selected conversion.</summary>
    /// <param name="index">Null for the original whole-bank result, or a selected sample.</param>
    /// <returns>Completion after original no-content results and absence of source access are checked.</returns>
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task RegisteredFsbPreparedPayloadPrecedesPhysicalAndSourceAccess(int? index)
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new WavePassThroughTestSource("absent.fsb.xen", () =>
            throw new InvalidOperationException("Prepared FSB must not open its original source."),
            Path.Combine(directory.Path, "absent.fsb.xen"));
        var request = new AudioConversionRequest(source, source.EntryName, "FSB3", directory.Path, "planned")
        {
            Payload = [1, 2, 3],
            BankSampleIndex = index
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.fsb3", request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(index is null, result.Skipped);
        Assert.Equal(index is null ? "Not an exact, supported FSB3.1 MP3/XMA bank" : null, result.ErrorMessage);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Null(result.OutputPath);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories));
    }

    /// <summary>Prepared THAW data still resolves the original filename's exact DAT and preserves whole-bank skip versus selected null behavior.</summary>
    /// <param name="index">Null for the whole bank, or one selected sample.</param>
    /// <returns>Completion after original companion identity, payload preservation and no process/output admission are checked.</returns>
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task RegisteredPreparedThawKeepsOriginalDatIdentityAndMissingCompanionResult(int? index)
    {
        var pair = ThawXmaBankTests.BuildPair();
        var original = pair.Wad.ToArray();
        using var directory = new AudioConversionTestDirectory();
        using var source = new ThawXmaBankTestSource(
            () => throw new InvalidOperationException("Prepared THAW must not open its original source."),
            name =>
            {
                Assert.Equal("music_xma.dat", name);
                return null;
            }, Path.Combine(directory.Path, "absent.wad"));
        var request = new AudioConversionRequest(source, "music_xma.wad", "THAW XMA", directory.Path, "renamed")
        {
            Payload = pair.Wad,
            BankSampleIndex = index
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.thaw-xma", request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(index is null, result.Skipped);
        Assert.Equal(index is null ? "Matching XMA .dat index not found" : null, result.ErrorMessage);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Null(result.OutputPath);
        Assert.Equal(["music_xma.dat"], source.CompanionReads);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(original, pair.Wad);
        Assert.Empty(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories));
    }

    /// <summary>Out-of-range selected ordinals return no path or whole-bank fallback before a synthetic encoded stream could reach an external decoder.</summary>
    /// <param name="format">The admitted encoded-bank family.</param>
    /// <param name="index">The original invalid sample ordinal.</param>
    /// <returns>Completion after selected null behavior, exact companion lookup and absence of output are checked.</returns>
    [Theory]
    [InlineData("FSB3", 2)]
    [InlineData("THAW XMA", -1)]
    public async Task RegisteredInvalidPreparedOrdinalNeverFallsBackToWholeBank(string format, int index)
    {
        var pair = ThawXmaBankTests.BuildPair();
        using var directory = new AudioConversionTestDirectory();
        using var fsb = new WavePassThroughTestSource("bank.fsb", () =>
            throw new InvalidOperationException("Prepared FSB must not open its source."));
        using var thaw = new ThawXmaBankTestSource(
            () => throw new InvalidOperationException("Prepared THAW must not open its source."),
            name =>
            {
                Assert.Equal("music_xma.dat", name);
                return pair.Index;
            });
        AssetSource source = format == "FSB3" ? fsb : thaw;
        var request = new AudioConversionRequest(source, "music_xma.wad", format, directory.Path, "planned")
        {
            Payload = format == "FSB3" ? Fsb3AudioBankTests.BuildMixedBank() : pair.Wad,
            BankSampleIndex = index
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            format == "FSB3" ? "audio.convert.fsb3" : "audio.convert.thaw-xma",
            request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Null(result.ErrorMessage);
        Assert.Null(result.OutputPath);
        Assert.Equal(0, fsb.Opens);
        Assert.Equal(0, fsb.Reads);
        Assert.False(fsb.Disposed);
        Assert.Equal(0, thaw.Opens);
        Assert.Equal(0, thaw.Reads);
        Assert.False(thaw.Disposed);
        Assert.Equal(format == "FSB3" ? Array.Empty<string>() : ["music_xma.dat"], thaw.CompanionReads);
        Assert.Empty(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories));
    }

    /// <summary>Pre-cancellation reaches both registrations before source opening, companion lookup or output admission.</summary>
    /// <param name="format">The original encoded-bank family.</param>
    /// <returns>Completion after the exact token and borrowed source boundaries are checked.</returns>
    [Theory]
    [InlineData("FSB3")]
    [InlineData("THAW XMA")]
    public async Task RegisteredPreCancellationPreventsSourceAndCompanionAccess(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        using var fsb = new WavePassThroughTestSource("unopened.fsb", () =>
            throw new InvalidOperationException("Canceled FSB must not open its source."));
        using var thaw = new ThawXmaBankTestSource(
            () => throw new InvalidOperationException("Canceled THAW must not open its source."),
            _ => throw new InvalidOperationException("Canceled THAW must not resolve a companion."));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        AssetSource source = format == "FSB3" ? fsb : thaw;
        var request = new AudioConversionRequest(source, "music_xma.wad", format, directory.Path, "planned")
        {
            BankSampleIndex = 1
        };

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                format == "FSB3" ? "audio.convert.fsb3" : "audio.convert.thaw-xma", request, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, fsb.Opens);
        Assert.Equal(0, fsb.Reads);
        Assert.False(fsb.Disposed);
        Assert.Equal(0, thaw.Opens);
        Assert.Equal(0, thaw.Reads);
        Assert.False(thaw.Disposed);
        Assert.Empty(thaw.CompanionReads);
        Assert.Empty(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories));
    }

    /// <summary>An original selected-source read failure remains primary while an independent close failure retains its exact retryable cursor.</summary>
    /// <param name="format">The FSB or THAW source-backed operation.</param>
    /// <returns>Completion after explicit retirement preserves the original failure, owner and untouched destination.</returns>
    [Theory]
    [InlineData("FSB3")]
    [InlineData("THAW XMA")]
    public async Task RegisteredReadFailureRetainsOriginalErrorAndRetirementOwner(string format)
    {
        var pair = ThawXmaBankTests.BuildPair();
        var encoded = format == "FSB3" ? Fsb3AudioBankTests.BuildMixedBank() : pair.Wad;
        using var directory = new AudioConversionTestDirectory();
        var original = new IOException("Original encoded-bank read failed.");
        var cleanup = new IOException("Independent encoded-bank cursor close failed.");
        using var cursor = new AudioRetirementTestStream(encoded)
        {
            ReadFailure = original,
            CloseFailure = cleanup,
            CloseFailuresRemaining = 1
        };
        using var fsb = new WavePassThroughTestSource("bank.fsb", () => cursor);
        using var thaw = new ThawXmaBankTestSource(() => cursor, name =>
        {
            Assert.Equal("music_xma.dat", name);
            return pair.Index;
        });
        AssetSource source = format == "FSB3" ? fsb : thaw;
        var request = new AudioConversionRequest(source, "music_xma.wad", format, directory.Path, "planned")
        {
            BankSampleIndex = 1
        };

        var failure = await Assert.ThrowsAsync<IOException>(() =>
            ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                format == "FSB3" ? "audio.convert.fsb3" : "audio.convert.thaw-xma",
                request, TestContext.Current.CancellationToken));

        Assert.Same(original, failure);
        Assert.Same(cleanup, failure.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.Same(cursor, failure.Data["AudioSourceInput.InputRetirement"]);
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(format == "FSB3" ? 1 : 0, fsb.Opens);
        Assert.Equal(format == "THAW XMA" ? 1 : 0, thaw.Opens);
        Assert.Equal(0, fsb.Reads);
        Assert.Equal(0, thaw.Reads);
        Assert.False(fsb.Disposed);
        Assert.False(thaw.Disposed);
        Assert.Empty(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories));
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
    }

    /// <summary>The real smallest referenced FSB XMA sample passes the actual registration with unchanged legacy WAV bytes, physical names and public result schema.</summary>
    /// <returns>Completion after only sample 686 is decoded through each existing route and original input remains read-only.</returns>
    [CorpusFact]
    public async Task RegisteredRealFsbSelectionPreservesLegacyWaveAndInternalOutputPath()
    {
        var input = RequireFixture("Tony Hawk's Proving Ground (2007-8-30, X360 - Final)",
            "DATA", "STREAMS", "vo_English.fsb.xen");
        using var original = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        var writeTime = File.GetLastWriteTimeUtc(input);
        using var directory = new AudioConversionTestDirectory();
        var expectedDirectory = Path.Combine(directory.Path, "legacy");
        var actualDirectory = Path.Combine(directory.Path, "registered");
        var expected = Fsb3AudioBank.ConvertSingleToWav(input, 686, expectedDirectory, TestContext.Current.CancellationToken);
        Assert.NotNull(expected);
        var request = new AudioConversionRequest(new FileSystemAssetSource(input), Path.GetFileName(input),
            "FSB3", actualDirectory, "caller-planned-stem") { BankSampleIndex = 686 };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.fsb3", request, TestContext.Current.CancellationToken);

        await AssertRealSelectionAsync(result, expected, expectedDirectory, actualDirectory, 48000, 1);
        Assert.Equal(81146064, original.Length);
        Assert.Equal(writeTime, File.GetLastWriteTimeUtc(input));
    }

    /// <summary>The real one-packet THAW sample passes the actual registration with its original DAT, legacy WAV bytes and physical sample path.</summary>
    /// <returns>Completion after only sample 14 is decoded through each existing route while WAD and DAT remain read-only.</returns>
    [CorpusFact]
    public async Task RegisteredRealThawSelectionPreservesLegacyWaveAndInternalOutputPath()
    {
        var input = RequireFixture("Tony Hawk's American Wasteland (2005-10-29, X360 - Final)",
            "data", "streams", "xma", "xma.wad");
        var indexPath = Path.ChangeExtension(input, ".dat");
        Assert.True(File.Exists(indexPath), "The original THAW DAT fixture is required.");
        using var original = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var index = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var writeTime = File.GetLastWriteTimeUtc(input);
        var indexWriteTime = File.GetLastWriteTimeUtc(indexPath);
        using var directory = new AudioConversionTestDirectory();
        var expectedDirectory = Path.Combine(directory.Path, "legacy");
        var actualDirectory = Path.Combine(directory.Path, "registered");
        var expected = ThawXmaBank.ConvertSingleToWav(input, 14, expectedDirectory, TestContext.Current.CancellationToken);
        Assert.NotNull(expected);
        var request = new AudioConversionRequest(new FileSystemAssetSource(input), Path.GetFileName(input),
            "THAW XMA", actualDirectory, "caller-planned-stem") { BankSampleIndex = 14 };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.thaw-xma", request, TestContext.Current.CancellationToken);

        await AssertRealSelectionAsync(result, expected, expectedDirectory, actualDirectory, 22050, 1);
        Assert.Equal(118450176, original.Length);
        Assert.Equal(71844, index.Length);
        Assert.Equal(writeTime, File.GetLastWriteTimeUtc(input));
        Assert.Equal(indexWriteTime, File.GetLastWriteTimeUtc(indexPath));
    }

    /// <summary>Resolves one exact named private fixture and the already-installed decoder without enumerating or copying a corpus.</summary>
    /// <param name="build">The historical build label resolved by the existing fixture configuration.</param>
    /// <param name="parts">The exact relative path observed in that original build.</param>
    /// <returns>The existing physical file, or an explicit fixture/decoder acceptance gap.</returns>
    private string RequireFixture(string build, params string[] parts)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Existing selected-bank corpus unavailable; real decoder acceptance remains open.");
        var input = Path.Combine([paths.SampleBuildsDir, paths.ResolveBuildName(build), .. parts]);
        Assert.SkipWhen(!File.Exists(input), "Named selected-bank fixture unavailable; real decoder acceptance remains open.");
        Assert.SkipWhen(SfdConverter.FindFfmpeg() is null, "Installed FFmpeg unavailable; real decoder acceptance remains open.");
        return input;
    }

    /// <summary>Checks one actual selected result and complete legacy WAV without exposing internal preview paths in public CLI serialization.</summary>
    /// <param name="result">The actual registered operation result.</param>
    /// <param name="expected">The unchanged physical single-sample helper's output.</param>
    /// <param name="expectedDirectory">The helper's isolated root.</param>
    /// <param name="actualDirectory">The registered operation's isolated root.</param>
    /// <param name="rate">The existing sample's independently recorded rate.</param>
    /// <param name="channels">The existing sample's independently recorded channel count.</param>
    /// <returns>Completion after actual PCM, names, header shape and public fields are checked.</returns>
    private static async Task AssertRealSelectionAsync(AudioConvertResult result, string expected,
        string expectedDirectory, string actualDirectory, int rate, int channels)
    {
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.NotNull(result.OutputPath);
        Assert.Equal(Path.Combine(actualDirectory, Path.GetRelativePath(expectedDirectory, expected)), result.OutputPath);
        Assert.Equal(result.OutputPath, Assert.Single(Directory.GetFiles(actualDirectory, "*", SearchOption.AllDirectories)));
        var expectedBytes = await File.ReadAllBytesAsync(expected, TestContext.Current.CancellationToken);
        var actualBytes = await File.ReadAllBytesAsync(result.OutputPath, TestContext.Current.CancellationToken);
        Assert.Equal(expectedBytes, actualBytes);
        Assert.True(RiffWaveReader.TryRead(actualBytes, out var wave));
        Assert.Equal(rate, wave.SampleRate);
        Assert.Equal(channels, wave.Channels);
        Assert.True(wave.DataLength > 0);
        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(result));
        Assert.Equal(["ErrorMessage", "Notice", "SamplesWritten", "Skipped", "Success"],
            serialized.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }
}
