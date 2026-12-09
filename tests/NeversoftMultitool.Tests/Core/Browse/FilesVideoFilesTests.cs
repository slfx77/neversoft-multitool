// SPDX-License-Identifier: 0BSD

using System.Text;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Nds;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Lifetime;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     N4b: the video files Explore &gt; Assets previews and converts, which must be the files the Video view's scans
///     listed, and the output stems they get, which must be the stems the Video view's planner gave its checked rows.
/// </summary>
public sealed class FilesVideoFilesTests
{
    /// <summary>Files' classifier with the video name rule, as FilesTab registers it.</summary>
    private static readonly BrowseClassifier Classifier = new([FilesVideoFiles.NameRule]);

    /// <summary>A complete MPEG-1 pack header, which the SFD and PSS gate admits.</summary>
    private static readonly byte[] Mpeg1 = [0x00, 0x00, 0x01, 0xBA, 0x21, 0x00, 0x01, 0x00, 0x01, 0x80, 0x00, 0x03];

    /// <summary>The names the Video view looked at have video media and stay files; other names have none.</summary>
    [Fact]
    public void NameRuleClaimsTheNamesTheVideoViewLookedAt()
    {
        foreach (var name in new[]
                 {
                     "intro.sfd", "INTRO.PSS", "logo.bik", "movie.bik.xen", "clip.pmf", "cd2.tgr", "music.SMO",
                     "fmv.vid", "intro.STR"
                 })
        {
            Assert.Equal(BrowseMedia.Video, FilesVideoFiles.NameRule(name));
            var classification = Classifier.Classify("Movies/" + name);
            Assert.Equal(BrowseMedia.Video, classification.Media);
            Assert.Equal(BrowseNodeKind.File, classification.Kind);
        }

        foreach (var name in new[] { "readme.txt", "CD.WAD", "movie.xen", "clip.mp4", "intro.str.bak" })
        {
            Assert.Equal(BrowseMedia.None, FilesVideoFiles.NameRule(name));
        }
    }

    /// <summary>A video file is a file with video media and bytes of its own; a folder and the root are not.</summary>
    [Fact]
    public async Task OnlyVideoNamedFilesAreVideoFiles()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(Loose);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        Assert.True(FilesVideoFiles.IsVideoFile(tree.Find("Movies/intro.sfd")!));
        Assert.True(FilesVideoFiles.IsVideoFile(tree.Find("Fonts/glyphs.sfd")!));
        Assert.False(FilesVideoFiles.IsVideoFile(tree.Find("readme.txt")!));
        Assert.False(FilesVideoFiles.IsVideoFile(tree.Find("Movies")!));
        Assert.False(FilesVideoFiles.IsVideoFile(tree.Root));
    }

    /// <summary>
    ///     A loose video file is admitted exactly when the Video view's folder scan (LooseVideoDiscovery) lists it: a
    ///     FontForge .sfd, a data .tgr, an AFS bank or a short file named .str, and a .vid that is no VID1 are not.
    /// </summary>
    [Fact]
    public async Task LooseFilesPassTheFolderScansGates()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(Loose);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        var listed = LooseVideoDiscovery.FindVideoFiles(folder.Root, token).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(4, listed.Count);
        foreach (var (path, _) in Loose.Where(static file =>
                     FilesVideoFiles.NameRule(Path.GetFileName(file.Path)) == BrowseMedia.Video))
        {
            var source = BrowseAssetSources.Create(tree.Find(path)!, tree)!;
            Assert.Equal(listed.Contains(folder.PathOf(path)), await FilesVideoFiles.IsAdmittedAsync(source, token));
        }
    }

    /// <summary>
    ///     An archive entry is admitted by the Video view's archive scan (ArchiveVideoAdmission): a TGR by its Bink
    ///     header, a .str by its name alone.
    /// </summary>
    [Fact]
    public async Task ArchiveEntriesPassTheArchiveScansGates()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("movies/intro.tgr", Bink()), ("data/level.tgr", Bytes("TGR\0", 12)),
            ("movies/attract.str", Bytes("AFS\0", 12)), ("readme.txt", [1]));
        await using var folder = BrowseTestFolder.CreateFiles(("MOVIES.WAD", wad), ("MOVIES.HED", hed));
        var snapshot = await folder.OpenArchiveAsync("MOVIES.WAD", token);
        await using var tree = await BrowseTree.LoadArchiveAsync(snapshot, Classifier, token);
        Assert.True(await AdmittedAsync(tree, "movies/intro.tgr", token));
        Assert.False(await AdmittedAsync(tree, "data/level.tgr", token));
        Assert.True(await AdmittedAsync(tree, "movies/attract.str", token));
        Assert.False(FilesVideoFiles.IsVideoFile(tree.Find("readme.txt")!));
    }

    /// <summary>
    ///     An Extract keeps the captured files the gates admit and names them as the Video view named its checked rows:
    ///     its planner over each file's name and its path below the opened folder, so two files of one stem get the
    ///     same suffixed stems as there and a file alone keeps its familiar stem.
    /// </summary>
    [Fact]
    public async Task FolderExportKeepsAdmittedFilesUnderTheVideoViewsStems()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(Loose);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        var output = Path.Combine(folder.Root, "out");
        string[] checkedPaths = ["Movies/intro.sfd", "Extras/intro.sfd", "Fonts/glyphs.sfd", "Movies/logo.bik"];
        var export = FilesVideoExport.Capture(tree, [.. checkedPaths.Select(path => tree.Find(path)!)], output)!;
        var requests = await export.CreateRequestsAsync(token);

        // The Video view's rows for the same checked files: name, and path relative to the opened folder.
        string[] admitted = ["Movies/intro.sfd", "Extras/intro.sfd", "Movies/logo.bik"];
        var stems = VideoOutputStemPlanner.Plan([.. admitted.Select(path => new VideoOutputStemInput(
            Path.GetFileName(path), Path.GetRelativePath(folder.Root, folder.PathOf(path))))]);
        Assert.Equal(admitted, requests.Select(static request => request.RelativePath));
        Assert.Equal(stems, requests.Select(static request => request.OutputStem!));
        Assert.Equal("logo", requests[2].OutputStem);
        Assert.NotEqual(requests[0].OutputStem, requests[1].OutputStem);
        Assert.All(requests, request => Assert.Equal(output, request.OutputDirectory));
        Assert.All(requests, static request => Assert.IsType<FileSystemAssetSource>(request.Source));
    }

    /// <summary>
    ///     An Extract asks the gates while it plans, before any part writes, under leases of its own: only the admitted
    ///     files stay in the video plan, so the Extract copies the others (a FontForge .sfd, an AFS bank named .str, a
    ///     data .tgr), and the plan names each admitted file's MP4 as its conversion will. With none admitted there is
    ///     no video plan, and every checked video is copied.
    /// </summary>
    [Fact]
    public async Task PlanningKeepsAdmittedVideosAndLeavesTheRestToTheCopies()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(Loose);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        var output = Path.Combine(folder.Root, "out");
        string[] admitted = ["Movies/intro.sfd", "Movies/logo.bik"];
        string[] refused = ["Fonts/glyphs.sfd", "Movies/afs.str", "Data/level.tgr"];
        var retained = new RetainedAsyncDisposal();
        var files = admitted.Concat(refused).Select(path => tree.Find(path)!).ToArray();
        var export = await FilesVideoExport.AdmitAsync(FilesVideoExport.Capture(tree, files, output), retained, token);
        Assert.NotNull(export);
        Assert.Equal(admitted, export.Files.Select(static file => file.Path));
        var requests = await export.CreateRequestsAsync(token);
        Assert.Equal(requests.Select(request => Path.Combine(output, request.OutputStem + ".mp4")),
            export.Outputs().Select(static planned => planned.Path));
        Assert.Null(await FilesVideoExport.AdmitAsync(
            FilesVideoExport.Capture(tree, [.. refused.Select(path => tree.Find(path)!)], output), retained, token));
        Assert.Null(await FilesVideoExport.AdmitAsync(null, retained, token));
        await retained.RetryFailedAsync();
    }

    /// <summary>
    ///     The gates read an opened archive's entries under the admission's leases; a TGR without a Bink header is left
    ///     to the copies.
    /// </summary>
    [Fact]
    public async Task PlanningReadsArchiveEntriesUnderItsOwnLeases()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("movies/intro.tgr", Bink()), ("data/level.tgr", Bytes("TGR\0", 12)));
        await using var folder = BrowseTestFolder.CreateFiles(("MOVIES.WAD", wad), ("MOVIES.HED", hed));
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        await tree.EnterArchiveAsync(tree.Find("MOVIES.WAD")!, null, token);
        var movie = tree.Find("MOVIES.WAD/movies/intro.tgr")!;
        var data = tree.Find("MOVIES.WAD/data/level.tgr")!;
        var export = await FilesVideoExport.AdmitAsync(
            FilesVideoExport.Capture(tree, [movie, data], folder.Root), new RetainedAsyncDisposal(), token);
        Assert.Equal([movie], export!.Files);
    }

    /// <summary>An archive source's entries are named from their paths in the archive, as the Video view did.</summary>
    [Fact]
    public async Task ArchiveExportNamesEntriesFromTheirArchivePaths()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("movies/intro.bik", Bink()), ("extras/intro.bik", Bink()));
        await using var folder = BrowseTestFolder.CreateFiles(("MOVIES.WAD", wad), ("MOVIES.HED", hed));
        var snapshot = await folder.OpenArchiveAsync("MOVIES.WAD", token);
        await using var tree = await BrowseTree.LoadArchiveAsync(snapshot, Classifier, token);
        var files = new[] { tree.Find("movies/intro.bik")!, tree.Find("extras/intro.bik")! };
        var requests = await FilesVideoExport.Capture(tree, files, folder.Root)!.CreateRequestsAsync(token);
        var stems = VideoOutputStemPlanner.Plan(
            [new VideoOutputStemInput("intro.bik", "movies/intro.bik"), new("intro.bik", "extras/intro.bik")]);
        Assert.Equal(stems, requests.Select(static request => request.OutputStem!));
        Assert.All(requests, static request => Assert.IsType<ArchiveAssetSource>(request.Source));
    }

    /// <summary>
    ///     A DS cart's movies are named as the Video view's folder scan named them (VideoCartridgeMovies.RelativePath):
    ///     entry path after the cart's path below the opened folder, so a movie and a loose file of one stem get the
    ///     planner's suffixed stems there too, and a movie alone keeps its familiar stem.
    /// </summary>
    [Fact]
    public async Task CartMoviesGetTheVideoViewsStems()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(("Movies/a.bik", Bink()),
            ("Carts/game.nds", NdsStreamingInputTests.BuildRom("a.bik", "b.bik")));
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        await tree.EnterArchiveAsync(tree.Find("Carts/game.nds")!, null, token);
        string[] paths = ["Movies/a.bik", "Carts/game.nds/a.bik", "Carts/game.nds/sub/b.bik"];
        var requests = await FilesVideoExport.Capture(tree, [.. paths.Select(path => tree.Find(path)!)], folder.Root)!
            .CreateRequestsAsync(token);

        var cart = Path.GetRelativePath(folder.Root, folder.PathOf("Carts/game.nds"));
        var stems = VideoOutputStemPlanner.Plan(
        [
            new VideoOutputStemInput("a.bik", Path.GetRelativePath(folder.Root, folder.PathOf("Movies/a.bik"))),
            new("a.bik", AssetPath.Normalize(Path.Combine(cart, "a.bik"))),
            new("b.bik", AssetPath.Normalize(Path.Combine(cart, "sub/b.bik")))
        ]);
        Assert.Equal(paths, requests.Select(static request => request.RelativePath));
        Assert.Equal(stems, requests.Select(static request => request.OutputStem!));
        Assert.NotEqual(requests[0].OutputStem, requests[1].OutputStem);
        Assert.Equal("b", requests[2].OutputStem);
        Assert.IsType<ArchiveAssetSource>(requests[1].Source);
    }

    /// <summary>
    ///     A checked folder gives each video file under it once, which the Video section governs; the checks count
    ///     them, and they show the Video section.
    /// </summary>
    [Fact]
    public async Task ChecksCaptureEveryCheckedVideoFile()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(Loose);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier, token);
        var checks = new FilesChecks(tree.Snapshot, tree.Root);
        Assert.Empty(checks.CaptureFiles(false));
        checks.Set(tree.Find("Movies")!, true);
        Assert.Equal(FilesExtractionKinds.Video, checks.CheckedKinds);
        var captured = checks.CaptureFiles(false)
            .Where(static node => FilesExtractionRules.KindsOf(node) == FilesExtractionKinds.Video)
            .Select(static node => node.Path).Order(StringComparer.Ordinal);
        Assert.Equal(
        [
            "Movies/afs.str", "Movies/clip.str", "Movies/fmv.vid", "Movies/intro.sfd", "Movies/logo.bik",
            "Movies/short.str"
        ], captured);
        Assert.Equal(6, checks.CheckedCount);
    }

    /// <summary>
    ///     The loose fixture: four files the folder scan lists (two SFD streams of one stem, a BIK, a 16-byte STR) and
    ///     five video names it does not (a FontForge font, a data TGR, an AFS bank and a short file named .str, and a
    ///     .vid that is no VID1), beside a text file.
    /// </summary>
    private static (string Path, byte[] Data)[] Loose =>
    [
        ("Movies/intro.sfd", Mpeg1), ("Extras/intro.sfd", Mpeg1), ("Movies/logo.bik", Bytes("BIKi", 12)),
        ("Movies/clip.str", Bytes("STR!", 12)), ("Fonts/glyphs.sfd", Encoding.ASCII.GetBytes("SplineFontDB: 3.0\n")),
        ("Data/level.tgr", Bytes("TGR\0", 12)), ("Movies/afs.str", Bytes("AFS\0", 12)),
        ("Movies/short.str", Bytes("STR!", 4)), ("Movies/fmv.vid", Bytes("VID?", 12)), ("readme.txt", [1, 2, 3])
    ];

    /// <summary>Whether an archive entry passes the gates.</summary>
    /// <param name="tree">The archive's tree.</param>
    /// <param name="path">The entry's path.</param>
    /// <param name="token">The test token.</param>
    /// <returns>The gate's answer.</returns>
    private static async Task<bool> AdmittedAsync(BrowseTree tree, string path, CancellationToken token)
    {
        var node = tree.Find(path)!;
        Assert.True(FilesVideoFiles.IsVideoFile(node));
        return await FilesVideoFiles.IsAdmittedAsync(BrowseAssetSources.Create(node, tree)!, token);
    }

    /// <summary>A Bink header followed by zeros.</summary>
    /// <returns>The bytes.</returns>
    private static byte[] Bink() => Bytes("BIKi", 28);

    /// <summary>An ASCII prefix followed by zeros.</summary>
    /// <param name="prefix">The first bytes.</param>
    /// <param name="zeros">How many zero bytes follow.</param>
    /// <returns>The bytes.</returns>
    private static byte[] Bytes(string prefix, int zeros) => [.. Encoding.ASCII.GetBytes(prefix), .. new byte[zeros]];
}
