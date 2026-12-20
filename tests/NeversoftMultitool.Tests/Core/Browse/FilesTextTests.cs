// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>Every Files string comes from the catalog, and the texts Files shows read as intended in English.</summary>
public sealed class FilesTextTests
{
    /// <summary>The keys the Files view's GUI code and XAML use, which the GUI-free test build cannot list itself.</summary>
    private static readonly string[] ViewKeys =
    [
        "Files.Status.Count", "Files.Status.Filtered", "Files.Status.Listing",
        "Files.Status.ListFailed", "Files.Status.PreviewFailed", "Files.Status.SettingsFailed",
        "Files.Status.Opening", "Files.Status.OpenFailed", "Files.Reason.NotArchive", "Files.Reason.DiscImage",
        "Files.Placeholder.Level", "Files.Placeholder.Item", "Files.Placeholder.None", "Files.Panel.Details",
        "Files.Column.Type", "Files.Details.Name", "Browser.Sort", "UI.FileName", "UI.Size", "UI.Folder", "UI.Properties",
        "Files.Status.OrderFailed", "Files.Status.ThumbnailsFailed", "Files.Reason.NotContainer",
        "Files.Sort.Help.None", "Files.Sort.Help.Ascending", "Files.Sort.Help.Descending", "Files.Preview.Mode",
        "Files.Preview.Mode.Preview", "Files.Preview.Mode.Contents", "TextureBrowser.Sequence",
        "TextureBrowser.Step", "TextureBrowser.SaveStep", "TextureBrowser.SaveSequence", "UI.Width.70071bce",
        "UI.Width", "UI.Auto", "Status.TexturePreviewFailed", "Status.TexturePreviewUnavailable",
        "Status.BitmapPreviewFailed", "BitmapBrowser.FrameDimensions", "BitmapBrowser.FrameDimensionsLimited",
        "BitmapBrowser.FramePreviewFailed", "BitmapBrowser.HeaderDimensions", "BitmapBrowser.AutoDimensions",
        "BitmapBrowser.ManualDimensions",
        // Step 7: the 3D preview, its Display and Render tabs and the model tiles.
        "UI.Display", "UI.Render", "UI.Wireframe", "UI.MeshSkeleton", "UI.ChooseFile", "UI.ChooseFromArchive",
        "UI.Clear", "UI.VisibilityGroups", "UI.SelectAMeshToInspectItsVisibilityGroups",
        "UI.ChooseTheExactSkeletonThatAuthoredThisXboxPCGameCubeMeshSJointIndices",
        "UI.ChooseAnExactSkeSkePs2SkeNgcOrSkeXbxEntryDirectlyFromAnArchive",
        "UI.ReturnThisMeshToHistoricalRigidOutput", "Models.VisibilityGroups.Loading",
        "Models.VisibilityGroups.Empty", "Models.VisibilityGroups.Available", "Models.VisibilityGroups.Unavailable",
        "Models.Skeleton.Rejected", "Models.Skeleton.ChooseLaterPs3", "Models.Skeleton.ChooseXen",
        "Models.Skeleton.ChoosePsp", "Models.Skeleton.ChooseExtracted", "Models.Skeleton.ArchiveEmptyLaterPs3",
        "Models.Skeleton.ArchiveEmptyXen", "Models.Skeleton.ArchiveEmptyPsp", "Models.Skeleton.ArchiveEmptyExtracted",
        "Models.Skeleton.ScanningArchive", "Models.Skeleton.Validating", "Models.Skeleton.RigidOutput",
        "Models.Skeleton.Summary", "Models.Skeleton.ArchiveTitle", "Models.Thumbnail.Failed",
        FilesModelViewing.WebCaptureUnavailableKey, FilesModelViewing.WorldCaptureUnavailableKey,
        // The Display tab's visibility section headings and the skeleton layout rejections, as catalogue texts.
        "Files.Display.VisibilitySection.LevelAreas", "Files.Display.VisibilitySection.Props",
        "Files.Display.VisibilitySection.AlternateGeometry", "Files.Display.VisibilitySection.MenuModels",
        "Files.Display.VisibilitySection.HiddenParts", "Files.Display.VisibilitySection.Other",
        "Models.Skeleton.NotExactThawXen", "Models.Skeleton.NotExactLaterXen", "Models.Skeleton.NotExactLaterPs3",
        // Step N3a: the Extraction settings page with the Textures section, and the tree's Expand all and Collapse all.
        "Files.Panel.Extraction",
        "Explore.Textures", "UI.CreateSubdirectories", "UI.IncludeDDS", "UI.IncludeMipAtlas", "UI.Extract", "UI.Cancel",
        "UI.ExpandAll.a3e586be", "UI.CollapseAll.25f7b372", "Progress.TextureExtracting",
        "Status.TextureExtractionFailed", "Status.TextureExtractionCancelling",
        // Step N2: checks, BMT's bottom strip, and Extract for the checked files.
        "UI.SelectAll", "UI.SelectNone", "Files.ExtractSelected", "Files.Extract.CheckedNamesOverlap",
        // Step N3b: the Bitmaps section, the bitmap conversion's progress and status, and Extract over both kinds.
        "Explore.Bitmaps", "Files.Extraction.Bitmaps.Help", "BitmapBrowser.Converting",
        "Status.BitmapConversionFailed", "Files.Extract.CheckedFilesHelp", "Files.Extract.NothingChecked",
        "Files.Extract.Failed",
        "Files.Extract.Cancelled",
        // Step N4b: the video surface, the Video section with its ffmpeg notice, and the video conversion.
        "Explore.Video", "Files.Extraction.Video.FfmpegMissing.Title", "Files.Extraction.Video.FfmpegMissing.Message",
        "Files.Preview.Video.Zoom", "UI.ZoomToFit", "UI.ClickOnAnEntryToPreview", "VideoPreview.Metadata",
        "VideoBrowser.ValueUnknown", "VideoPreview.Error", "VideoPreview.PreparationFailed",
        "VideoPreview.FfmpegRequired", "VideoPreview.ConversionFailed", "VideoPreview.SourceRetirementFailed",
        "Progress.VideoConverting", "Status.VideoConversionFailed", "Files.Extract.NoVideos",
        // Step N3c: extraction as BMT's (copies by default), the Archives section, Convert and format per section,
        // "Do not convert common formats", one short line per section, and the copy's progress and status.
        "Files.Extraction.Archives", "Files.Extraction.Archives.Recursive", "Files.Extraction.Archives.Help",
        "Files.Extraction.ConvertTextures", "Files.Extraction.ConvertBitmaps", "Files.Extraction.ConvertVideos",
        "Files.Extraction.OutputFormat", "Files.Extraction.Format.Png", "Files.Extraction.Format.Mp4",
        "Files.Extraction.KeepCommonFormats", "Files.Extraction.Textures.KeepCommonFormats.Help",
        "Files.Extraction.Bitmaps.KeepCommonFormats.Help", "Files.Extraction.Textures.Help",
        "Files.Extraction.Video.Help", "Progress.ExtractingFiles", "Status.FilesExtracted",
        "Files.Extract.OutputsOverlap",
        // N3c fix round 3: BMT's Extraction results, and the reasons a file the converters wrote nothing for gives.
        "Files.Extraction.Results", "Files.Extract.Written", "Files.Extract.NoOutput", "Files.Extract.Skipped",
        // Step N4a: the Audio section and the audio conversion's progress and failure.
        "Explore.Audio", "Files.Extraction.ConvertAudio", "Files.Extraction.Format.Wav", "Files.Extraction.Audio.Help",
        "Progress.AudioConverting", "Status.AudioConversionFailed"
    ];

    /// <summary>
    ///     The parts' own summaries, which an Extract no longer shows (it ends with one summary of every part,
    ///     <see cref="FilesExtractionResults.Summary" />).
    /// </summary>
    private static readonly string[] RetiredPartSummaries =
    [
        "Status.TextureExtractionCancelled", "Status.TextureExtractionCompleted", "Status.BitmapConversionCompleted",
        "Status.BitmapConversionCancelled", "Status.VideoConversionCanceled", "Status.VideoConversionCompleted"
    ];

    private static readonly IStringCatalog English = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));

    [Fact]
    public void EveryKeyResolves()
    {
        foreach (var key in FilesDisplayText.Keys.Concat(FilesDetailsDocument.Keys).Concat(ViewKeys))
        {
            Assert.NotEqual(key, English.GetString(key));
        }
    }

    [Fact]
    public void KindsReadAsNames()
    {
        Assert.Equal(["Folder", "Archive", "Container", "File", "Member"],
            new[]
            {
                BrowseNodeKind.Folder, BrowseNodeKind.Archive, BrowseNodeKind.Container, BrowseNodeKind.File,
                BrowseNodeKind.Member
            }.Select(static kind => FilesDisplayText.Kind(kind).Resolve(English)));
    }

    /// <summary>Several media read as one list in a fixed order; none gives no text.</summary>
    [Fact]
    public void MediaReadAsOneList()
    {
        Assert.Equal("Model, Texture",
            FilesDisplayText.Media(BrowseMedia.Texture | BrowseMedia.Model)!.Resolve(English));
        Assert.Equal("Image", FilesDisplayText.Media(BrowseMedia.Bitmap)!.Resolve(English));
        Assert.Null(FilesDisplayText.Media(BrowseMedia.None));
    }

    /// <summary>The Type column shows the media, or the kind when the name claims none; a folder is always "Folder".</summary>
    [Fact]
    public async Task TypeColumnShowsMediaOrKind()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(BrowseClassifierTests.WithTextureRule, token);
        Assert.Equal("Model, Texture", FilesDisplayText.Type(tree.Find("Psx/Ps1/bits.psx")!).Resolve(English));
        Assert.Equal("Archive", FilesDisplayText.Type(tree.Find("Archives/CD.WAD")!).Resolve(English));
        Assert.Equal("File", FilesDisplayText.Type(tree.Find("readme.txt")!).Resolve(English));
        Assert.Equal("Folder", FilesDisplayText.Type(tree.Find("Psx")!).Resolve(English));
    }

    [Fact]
    public void SizesReadInBytesThenUnits()
    {
        Assert.Equal("512 bytes", FilesDisplayText.Size(512)!.Resolve(English));
        Assert.Equal("1,023 bytes", FilesDisplayText.Size(1023)!.Resolve(English));
        Assert.Equal("2.0 KB", FilesDisplayText.Size(2048)!.Resolve(English));
        Assert.Equal("5.0 MB", FilesDisplayText.Size(5L * 1024 * 1024)!.Resolve(English));
        Assert.Equal("3.00 GB", FilesDisplayText.Size(3L * 1024 * 1024 * 1024)!.Resolve(English));
        Assert.Null(FilesDisplayText.Size(null));
        Assert.Null(FilesDisplayText.Size(-1));
    }

    /// <summary>A file's details: name, path from the source root, kind, media and size.</summary>
    [Fact]
    public async Task FileDetailsListItsFacts()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var document = FilesDetailsDocument.Create(tree.Find("Psx/Ps1/bits.psx")!, tree.Snapshot.Source,
            tree.Snapshot.Generation);
        Assert.Equal("bits.psx", document.Title.Resolve(English));
        Assert.Equal(
            [
                ("Name", "bits.psx"), ("Path", folder.Name + "/Psx/Ps1/bits.psx"), ("Kind", "File"),
                ("Media", "Model"), ("Size", "5 bytes")
            ],
            document.Facts.Select(static fact => (fact.Name.Resolve(English), fact.Value.Resolve(English))));
    }

    /// <summary>A loaded level's details also say how many items it holds; a folder has no media or size.</summary>
    [Fact]
    public async Task LevelDetailsCountItsItems()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var document = FilesDetailsDocument.Create(tree.Find("Psx/Ps1")!, tree.Snapshot.Source,
            tree.Snapshot.Generation);
        Assert.Equal(
            [("Name", "Ps1"), ("Path", folder.Name + "/Psx/Ps1"), ("Kind", "Folder"), ("Contains", "3 items")],
            document.Facts.Select(static fact => (fact.Name.Resolve(English), fact.Value.Resolve(English))));
        Assert.Equal(folder.Name, FilesDetailsDocument.PathOf(tree.Root));
    }

    /// <summary>The status line, placeholder and failure texts format their arguments.</summary>
    [Fact]
    public void ViewTextsFormatTheirArguments()
    {
        Assert.Equal("1,234 items", English.Format("Files.Status.Count", 1234));
        Assert.Equal("2 of 9 items", English.Format("Files.Status.Filtered", 2, 9));
        Assert.Equal("Listing Sample...", English.Format("Files.Status.Listing", "Sample"));
        Assert.Equal("Ps1: 3 items", English.Format("Files.Placeholder.Level", "Ps1", 3));
        Assert.Equal("bits.psx: Model", English.Format("Files.Placeholder.Item", "bits.psx", "Model"));
        Assert.Equal("Extract selected", English.GetString("Files.ExtractSelected"));
        Assert.Equal("Extraction failed: disk full", English.Format("Files.Extract.Failed", "disk full"));
        Assert.Equal("320x240 | 0:42 | 1.2 MB", English.Format("VideoPreview.Metadata", "320x240", "0:42", "1.2 MB"));
        Assert.Equal("The checked items hold no files to extract.", English.GetString("Files.Extract.NothingChecked"));
        Assert.Equal("Extracted 3 file(s), 1 failed, in 0.50s", English.Format("Status.FilesExtracted", 3, 1, 0.5));
        Assert.Equal("Extraction cancelled. Files already written are kept.",
            English.GetString("Files.Extract.Cancelled"));
        Assert.Equal("RLE, BMR and ZLB use the width set in the preview.",
            English.GetString("Files.Extraction.Bitmaps.Help"));
        Assert.Equal("The checked video files hold no video to convert.", English.GetString("Files.Extract.NoVideos"));
        Assert.Equal("Output names overlap. Turn on Create subdirectories, or check fewer files.",
            English.GetString("Files.Extract.CheckedNamesOverlap"));
        Assert.Equal(@"Two checked files would write C:\out\CD.WAD\same.bin.",
            English.Format("Files.Extract.OutputsOverlap", @"C:\out\CD.WAD\same.bin"));
    }

    /// <summary>
    ///     The Extraction results read as BMT's ("Extraction results", "Extracted", "The converter produced no
    ///     output."), a file the texture exporter skipped says why, and the parts' own summaries are gone from the
    ///     catalog.
    /// </summary>
    [Fact]
    public void ExtractionResultsReadAsBmtsAndThePartSummariesAreGone()
    {
        Assert.Equal("Extraction results", English.GetString("Files.Extraction.Results"));
        Assert.Equal("Extracted", English.GetString("Files.Extract.Written"));
        Assert.Equal("The converter produced no output.", English.GetString("Files.Extract.NoOutput"));
        Assert.Equal("Nothing written: the file holds no texture, or its outputs already exist.",
            English.GetString("Files.Extract.Skipped"));
        foreach (var key in RetiredPartSummaries)
        {
            Assert.Equal(key, English.GetString(key));
        }
    }

    /// <summary>
    ///     Each "Do not convert common formats" box names only the formats it keeps, and the output formats are catalog
    ///     texts; the shared help the two boxes had is gone.
    /// </summary>
    [Fact]
    public void KeepCommonHelpNamesEachBoxsOwnFormats()
    {
        Assert.Equal("Standard PNG and BMP files stay as they are.",
            English.GetString("Files.Extraction.Textures.KeepCommonFormats.Help"));
        Assert.Equal("Standard GIF, JPEG and single-image TIFF files stay as they are.",
            English.GetString("Files.Extraction.Bitmaps.KeepCommonFormats.Help"));
        Assert.Equal("PNG", English.GetString("Files.Extraction.Format.Png"));
        Assert.Equal("MP4", English.GetString("Files.Extraction.Format.Mp4"));
        const string sharedHelp = "Files.Extraction.KeepCommonFormats.Help";
        Assert.Equal(sharedHelp, English.GetString(sharedHelp));
    }

    /// <summary>Opening an archive names it, then the nested archive being opened; a failed open says why.</summary>
    [Fact]
    public void ArchiveOpenTextsFormatTheirArguments()
    {
        Assert.Equal("Opening CD.WAD...", English.Format("Files.Status.Opening", "CD.WAD"));
        Assert.Equal("Opening CD.WAD::pre/Ap.pre...", English.Format("Files.Status.Opening", "CD.WAD::pre/Ap.pre"));
        Assert.Equal("CD.WAD could not be opened: it is not an archive this tool can open",
            DocumentText.Resource("Files.Status.OpenFailed", "CD.WAD", BrowseTree.NotAnArchive).Resolve(English));
    }

    /// <summary>An archive name that did not open is a file whose details say why.</summary>
    [Fact]
    public async Task FailedArchiveDetailsSayWhy()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/CD.WAD")!;
        await tree.EnterArchiveAsync(wad, null, token);
        var document = FilesDetailsDocument.Create(wad, tree.Snapshot.Source, tree.Snapshot.Generation);
        Assert.Equal(
            [
                ("Name", "CD.WAD"), ("Path", folder.Name + "/Archives/CD.WAD"), ("Kind", "File"),
                ("Size", "4 bytes"), ("Not opened", "it is not an archive this tool can open")
            ],
            document.Facts.Select(static fact => (fact.Name.Resolve(English), fact.Value.Resolve(English))));
    }

    /// <summary>A texture whose archive name did not open shows no failure: it is still the texture it was.</summary>
    [Fact]
    public async Task MediaFileThatDidNotOpenShowsNoFailure()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(new BrowseClassifier([
            static name => name.EndsWith(".wad", StringComparison.OrdinalIgnoreCase) ? BrowseMedia.Texture : BrowseMedia.None
        ]), token);
        var wad = tree.Find("Archives/CD.WAD")!;
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.Equal(BrowseChildState.Failed, wad.ChildState);
        var document = FilesDetailsDocument.Create(wad, tree.Snapshot.Source, tree.Snapshot.Generation);
        Assert.DoesNotContain("Not opened", document.Facts.Select(static fact => fact.Name.Resolve(English)));
    }

    /// <summary>A disc image says where it can be read instead of claiming the tool cannot open it.</summary>
    [Fact]
    public void DiscImageReasonPointsToArchiveExtractor()
    {
        Assert.Equal("GAME.ISO could not be opened: disc images open in Archive Extractor under Tools, not yet in Files",
            DocumentText.Resource("Files.Status.OpenFailed", "GAME.ISO", BrowseTree.DiscImageNotListed)
                .Resolve(English));
    }

    /// <summary>Two rows with one name get different automation identifiers, from their paths.</summary>
    [Fact]
    public async Task RowsWithOneNameHaveDistinctAutomationIds()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("Psx/Ps1/bits.psx", 5), ("Psx/Xbox/bits.psx", 5));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        Assert.Equal("Files.Item.Psx/Ps1/bits.psx", FilesDisplayText.ItemAutomationId(tree.Find("Psx/Ps1/bits.psx")!));
        Assert.Equal("Files.Item.Psx/Xbox/bits.psx",
            FilesDisplayText.ItemAutomationId(tree.Find("Psx/Xbox/bits.psx")!));
    }
}
