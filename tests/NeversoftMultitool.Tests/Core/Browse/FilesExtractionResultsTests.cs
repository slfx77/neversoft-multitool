// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     N3c fix round 3: one Extract ends with one summary of all its parts, on the page and in the window status alike,
///     and each file's line says why it failed, as BMT's Extraction results do.
/// </summary>
public sealed class FilesExtractionResultsTests
{
    private static readonly IStringCatalog English = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));

    /// <summary>
    ///     The summary counts the files every part wrote and failed, from any thread, with the whole Extract's time;
    ///     the last part's own count is not the Extract's.
    /// </summary>
    [Fact]
    public void TheSummaryCountsEveryPartsFilesInTheWholeExtractsTime()
    {
        var results = new FilesExtractionResults();
        // The copies, then one converted bitmap, as the review's run: 717 written by the copies, 1 by the bitmaps.
        Parallel.For(0, 717, index => results.Written("CD.WAD/file" + index.ToString(CultureInfo.InvariantCulture)));
        results.Failed("CD.WAD/b_hawk01.bmp", @"Another checked file already wrote C:\out\CD.WAD\b_hawk01.bmp");
        results.Written("CD.WAD/title_h.zlb");
        var (key, arguments) = results.Summary(false, TimeSpan.FromSeconds(2.5));
        Assert.Equal(FilesExtractionResults.ExtractedKey, key);
        Assert.Equal([718, 1, 2.5], arguments);
        Assert.Equal("Extracted 718 file(s), 1 failed, in 2.50s", English.Format(key, arguments));
    }

    /// <summary>Cancel ends the Extract with one message, whatever its parts counted or failed.</summary>
    [Fact]
    public void CancelEndsTheExtractWithOneMessage()
    {
        var results = new FilesExtractionResults();
        results.Written("a.bin");
        results.Fault("Status.TextureExtractionFailed", "disk full");
        var (key, arguments) = results.Summary(true, TimeSpan.FromSeconds(1));
        Assert.Equal("Extraction cancelled. Files already written are kept.", English.Format(key, arguments));
    }

    /// <summary>
    ///     A part that failed as a whole is the Extract's summary, as BMT shows a failed export; the first one.
    /// </summary>
    [Fact]
    public void APartsFailureIsTheSummaryInPlaceOfTheCounts()
    {
        var results = new FilesExtractionResults();
        results.Written("a.bin");
        results.Fault("Status.TextureExtractionFailed", "disk full");
        results.Fault("Files.Extract.Failed", "later");
        var (key, arguments) = results.Summary(false, TimeSpan.FromSeconds(1));
        Assert.Equal("Texture extraction failed: disk full", English.Format(key, arguments));
    }

    /// <summary>
    ///     Each file's line comes out once, in the order the parts reported it, with "why" for a failure: the failure's
    ///     own text, BMT's "The converter produced no output." when a converter gave none, or a part's one reason for
    ///     each of its files.
    /// </summary>
    [Fact]
    public void EachLineSaysWhyItsFileFailed()
    {
        var results = new FilesExtractionResults();
        results.Written("CD.WAD/a.bin");
        results.Failed("CD.WAD/b.bin", @"Another checked file already wrote C:\out\CD.WAD\b.bin");
        results.Failed("x.tex", (string?)null);
        results.Refused([Node("movies/intro.str"), Node("movies/outro.str")], "Files.Extract.NoVideos");
        List<(string Path, string? Reason)> lines = [];
        while (results.TryTake(out var line))
        {
            lines.Add((line.Path, line.Failure?.Resolve(English)));
        }

        Assert.Equal(
        [
            ("CD.WAD/a.bin", null), ("CD.WAD/b.bin", @"Another checked file already wrote C:\out\CD.WAD\b.bin"),
            ("x.tex", "The converter produced no output."),
            ("movies/intro.str", "The checked video files hold no video to convert."),
            ("movies/outro.str", "The checked video files hold no video to convert.")
        ], lines);
        Assert.False(results.TryTake(out _));
        Assert.Equal((1, 4), (results.WrittenCount, results.FailedCount));
    }

    /// <summary>A file node of the given tree path.</summary>
    /// <param name="path">The tree path.</param>
    /// <returns>The node.</returns>
    private static BrowseNode Node(string path) => new(Path.GetFileName(path), path,
        new BrowseClassification(BrowseNodeKind.File, BrowseMedia.None, false), 4, null,
        new SourceEntryOrigin(new AssetReference("test:", path), null));
}
