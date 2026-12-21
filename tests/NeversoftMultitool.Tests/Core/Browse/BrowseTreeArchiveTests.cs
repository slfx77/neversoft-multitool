// SPDX-License-Identifier: 0BSD

using System.Collections.Concurrent;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Tests.Helpers;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     Archives entered in place in Files: a root archive of the folder opens in its own scope with every archive nested
///     in it, its entries are listed under their folders and read from the archive, and what does not open says why.
/// </summary>
public sealed class BrowseTreeArchiveTests(TestPaths paths)
{
    [Fact]
    public async Task PreviewSaveProtectsThePhysicalRootOfANestedArchive()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("game.jar", BrowseTestArchives.Jar(("res/picture.png", [1, 2, 3]))));
        await using var folder = BrowseTestFolder.CreateFiles(("TEST.WAD", wad), ("TEST.HED", hed));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await tree.EnterArchiveAsync(tree.Find("TEST.WAD")!, null, token);
        await tree.EnterArchiveAsync(tree.Find("TEST.WAD/game.jar")!, null, token);
        var picture = tree.Find("TEST.WAD/game.jar/res/picture.png");
        Assert.NotNull(picture);
        Assert.Equal(folder.PathOf("TEST.WAD"), BrowseAssetSources.PhysicalInputPath(picture, tree));
    }

    private static readonly byte[] Text = [9, 8];

    [Fact]
    public async Task EnteredArchiveListsEntriesUnderFolders()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("data/one.bin", [1]), ("top.txt", [2, 3]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/TEST.WAD")!;
        Assert.Equal(BrowseNodeKind.Archive, wad.Kind);
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.True(BrowseNavigation.CanShow(wad));
        Assert.Equal(["data", "top.txt"], wad.Children.Select(static node => node.Name));
        var one = tree.Find("Archives/TEST.WAD/data/one.bin")!;
        Assert.Equal(1, one.Size);
        Assert.Same(wad.Children[0], one.Parent);
        Assert.Equal("data/one.bin", Assert.IsType<ArchiveEntryOrigin>(one.Origin).Entry.FullName);
        Assert.Equal(2, tree.FileCount);
    }

    /// <summary>Entries are read from the archive itself, under the scope's lease.</summary>
    [Fact]
    public async Task EntryReaderReadsEntryBytes()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("data/one.bin", [1]), ("top.txt", [2, 3]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await tree.EnterArchiveAsync(tree.Find("Archives/TEST.WAD")!, null, token);
        await using var reader = await BrowseContentReaders.CreateAsync(tree.Find("Archives/TEST.WAD/top.txt")!, tree);
        Assert.NotNull(reader);
        Assert.Equal(2, reader.Length);
        var page = await reader.ReadAsync(0, 64, token);
        Assert.Equal(new byte[] { 2, 3 }, page.Bytes.ToArray());
    }

    /// <summary>
    ///     One lifetime per entered root archive: the JAR inside the WAD was opened with it before its scan completed,
    ///     so entering the JAR opens nothing, and nothing can be registered on that lifetime any more (A2).
    /// </summary>
    [Fact]
    public async Task NestedArchivesOpenInTheSameScope()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("game.jar", BrowseTestArchives.Jar(("res/a.txt", Text))), ("top.txt", [1]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await tree.EnterArchiveAsync(tree.Find("Archives/TEST.WAD")!, null, token);
        var game = tree.Find("Archives/TEST.WAD/game.jar")!;
        Assert.Equal(BrowseNodeKind.Archive, game.Kind);
        var gameOrigin = Assert.IsType<ArchiveEntryOrigin>(game.Origin);
        var scope = gameOrigin.Scope;
        Assert.Equal(1, scope.NestedCount);
        using var probe = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => scope.Lifetime.RegisterResource(probe));
        await tree.EnterArchiveAsync(game, null, token);
        Assert.Equal(["META-INF", "res"], game.Children.Select(static node => node.Name));
        var text = tree.Find("Archives/TEST.WAD/game.jar/res/a.txt")!;
        var origin = Assert.IsType<ArchiveEntryOrigin>(text.Origin);
        Assert.Same(scope, origin.Scope);
        Assert.Same(scope.NestedOf(gameOrigin.FileSystem, gameOrigin.Entry), origin.FileSystem);
        await using var reader = await BrowseContentReaders.CreateAsync(text, tree);
        Assert.NotNull(reader);
        Assert.Equal(Text, (await reader.ReadAsync(0, 64, token)).Bytes.ToArray());
    }

    /// <summary>C7: an entry with an archive name that its scope could not open is a file, not a level to open.</summary>
    [Fact]
    public async Task EntryWithArchiveNameThatDidNotOpenIsFile()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("inner.pre", [5, 6, 7]), ("top.txt", [1]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await tree.EnterArchiveAsync(tree.Find("Archives/TEST.WAD")!, null, token);
        var inner = tree.Find("Archives/TEST.WAD/inner.pre")!;
        Assert.Equal(BrowseNodeKind.File, inner.Kind);
        Assert.True(inner.HasArchiveName);
        Assert.False(BrowseNavigation.CanEnter(inner));
        await Assert.ThrowsAsync<ArgumentException>(() => tree.EnterArchiveAsync(inner, null, token));
    }

    /// <summary>An archive name that does not open (a WAD without its HED) becomes a file with the reason.</summary>
    [Fact]
    public async Task NotAnArchiveBecomesFileWithReason()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/CD.WAD")!;
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.Equal(BrowseNodeKind.File, wad.Kind);
        Assert.Equal(BrowseChildState.Failed, wad.ChildState);
        Assert.Same(BrowseTree.NotAnArchive, wad.FailureReason);
        Assert.True(BrowseNavigation.ReportsFailure(wad));
        Assert.False(BrowseNavigation.CanEnter(wad));
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.Equal(BrowseChildState.Failed, wad.ChildState);
    }

    /// <summary>B1: a media file with an archive name that opens becomes an archive and keeps its media.</summary>
    [Fact]
    public async Task MediaFileWithArchiveNameOpensAsArchive()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("top.txt", [1]));
        await using var tree = await folder.LoadFolderTreeAsync(new BrowseClassifier([WadAsTexture]), token);
        var wad = tree.Find("Archives/TEST.WAD")!;
        Assert.Equal(BrowseNodeKind.File, wad.Kind);
        Assert.True(BrowseNavigation.CanOpen(wad));
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.Equal(BrowseNodeKind.Archive, wad.Kind);
        Assert.Equal(BrowseMedia.Texture, wad.Media);
        Assert.Equal("top.txt", Assert.Single(wad.Children).Name);
    }

    /// <summary>
    ///     B1: a media file whose archive name does not open stays the media file it was, and declines silently: no
    ///     status note and no Details fact (every x.img.ps2 texture).
    /// </summary>
    [Fact]
    public async Task MediaFileThatDoesNotOpenStaysFile()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(new BrowseClassifier([WadAsTexture]), token);
        var wad = tree.Find("Archives/CD.WAD")!;
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.Equal(BrowseNodeKind.File, wad.Kind);
        Assert.Equal(BrowseMedia.Texture, wad.Media);
        Assert.Equal(BrowseChildState.Failed, wad.ChildState);
        Assert.False(BrowseNavigation.ReportsFailure(wad));
    }

    /// <summary>
    ///     A disc image is not listed in Files yet: it keeps its kind and says that Archive Extractor reads it, instead
    ///     of claiming the tool cannot open it. Nothing is opened, so no scope is kept.
    /// </summary>
    [Fact]
    public async Task DiscImageIsDeclinedWithItsReason()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.CreateFiles(("Discs/GAME.ISO", Iso9660Image()));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var disc = tree.Find("Discs/GAME.ISO")!;
        Assert.Equal(BrowseNodeKind.Archive, disc.Kind);
        await tree.EnterArchiveAsync(disc, null, token);
        Assert.Equal(BrowseNodeKind.Archive, disc.Kind);
        Assert.Equal(BrowseChildState.Failed, disc.ChildState);
        Assert.Same(BrowseTree.DiscImageNotListed, disc.FailureReason);
        Assert.True(BrowseNavigation.ReportsFailure(disc));
        Assert.Equal(0, tree.ScopeCount);
    }

    /// <summary>An entered archive's own entries arrive sorted from the worker: folders first, then natural name order.</summary>
    [Fact]
    public async Task EnteredArchiveOrdersFoldersFirstThenNames()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("item10.bin", [1]), ("z/one.bin", [2]), ("b.txt", [3]), ("item9.bin", [4]),
            ("a.txt", [5]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/TEST.WAD")!;
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.Equal(["z", "a.txt", "b.txt", "item9.bin", "item10.bin"], wad.Children.Select(static node => node.Name));
    }

    /// <summary>An archive opened as the source is entered at load; its nested archives open like any other.</summary>
    [Fact]
    public async Task ArchiveSourceOpensItsNestedArchives()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("game.jar", BrowseTestArchives.Jar(("res/a.txt", Text))));
        var snapshot = await folder.OpenArchiveAsync("Archives/TEST.WAD", token);
        await using var tree = await BrowseTree.LoadArchiveAsync(snapshot, new BrowseClassifier(), token);
        var game = Assert.Single(tree.Root.Children);
        Assert.Equal(BrowseNodeKind.Archive, game.Kind);
        await tree.EnterArchiveAsync(game, null, token);
        Assert.NotNull(tree.Find("game.jar/res/a.txt"));
    }

    /// <summary>Entering again shows the same listing without opening anything.</summary>
    [Fact]
    public async Task SecondEnterReusesListing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("top.txt", [1]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/TEST.WAD")!;
        await tree.EnterArchiveAsync(wad, null, token);
        var first = wad.Children;
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.Same(first, wad.Children);
    }

    /// <summary>A canceled open leaves the archive as it was, to be opened again.</summary>
    [Fact]
    public async Task CanceledEnterLeavesNodeNotLoaded()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("top.txt", [1]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/TEST.WAD")!;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            tree.EnterArchiveAsync(wad, null, canceled.Token));
        Assert.Equal(BrowseChildState.NotLoaded, wad.ChildState);
        Assert.Equal(BrowseNodeKind.Archive, wad.Kind);
        await tree.EnterArchiveAsync(wad, null, token);
        Assert.True(BrowseNavigation.CanShow(wad));
    }

    /// <summary>The open reports the nested archive it is opening, for the "Opening" status.</summary>
    [Fact]
    public async Task OpenReportsNestedArchives()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = WadFolder(("game.jar", BrowseTestArchives.Jar(("res/a.txt", Text))));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var reports = new Reports();
        await tree.EnterArchiveAsync(tree.Find("Archives/TEST.WAD")!, reports, token);
        Assert.EndsWith("::game.jar", Assert.Single(reports.Items));
    }

    /// <summary>
    ///     Disposing the tree retires every scope and refuses new opens; a reader made before keeps its archive open
    ///     until it is disposed.
    /// </summary>
    [Fact]
    public async Task DisposeRetiresScopesAfterReaders()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("top.txt", [2, 3]));
        await using var folder = BrowseTestFolder.CreateFiles(("Archives/TEST.WAD", wad), ("Archives/TEST.HED", hed),
            ("Other/CD.WAD", [0]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await tree.EnterArchiveAsync(tree.Find("Archives/TEST.WAD")!, null, token);
        var top = tree.Find("Archives/TEST.WAD/top.txt")!;
        var scope = Assert.IsType<ArchiveEntryOrigin>(top.Origin).Scope;
        await using var reader = await BrowseContentReaders.CreateAsync(top, tree);
        Assert.NotNull(reader);
        await tree.DisposeAsync();
        Assert.False(tree.Holds(scope));
        Assert.Throws<ObjectDisposedException>(() => scope.AcquireLease());
        Assert.Null(await BrowseContentReaders.CreateAsync(top, tree));
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            tree.EnterArchiveAsync(tree.Find("Other/CD.WAD")!, null, token));
        Assert.Equal(new byte[] { 2, 3 }, (await reader.ReadAsync(0, 64, token)).Bytes.ToArray());
    }

    /// <summary>The real THPS test PKR, entered from its folder, lists every entry its archive reader lists.</summary>
    [Fact]
    public async Task EnteredPkrListsEveryEntry()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = paths.PkrDir;
        Assert.SkipWhen(directory is null || !File.Exists(Path.Combine(directory, "test.pkr")),
            "test.pkr not available");
        int expected;
        using (var archive = ArchiveFileSystem.TryOpen(Path.Combine(directory!, "test.pkr")))
        {
            Assert.NotNull(archive);
            expected = archive.Entries.Count;
        }

        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(directory!), token);
        await using var tree = await BrowseTree.LoadFolderAsync(session.Current!, new BrowseClassifier(), token);
        var pkr = tree.Find("test.pkr")!;
        await tree.EnterArchiveAsync(pkr, null, token);
        Assert.True(BrowseNavigation.CanShow(pkr));
        Assert.Equal(expected, CountEntries(pkr));
    }

    /// <summary>
    ///     The smallest image the disc reader recognises: 17 sectors of 2048 bytes, sector 16 holding an ISO 9660
    ///     primary volume descriptor (type 1, "CD001").
    /// </summary>
    /// <returns>The image bytes.</returns>
    private static byte[] Iso9660Image()
    {
        var image = new byte[17 * 2048];
        image[16 * 2048] = 1;
        "CD001"u8.CopyTo(image.AsSpan(16 * 2048 + 1));
        return image;
    }

    /// <summary>A folder holding Archives/TEST.WAD and its HED.</summary>
    /// <param name="entries">The WAD's entries.</param>
    /// <returns>The owned folder.</returns>
    private static BrowseTestFolder WadFolder(params (string Name, byte[] Data)[] entries)
    {
        var (wad, hed) = BrowseTestArchives.Wad(entries);
        return BrowseTestFolder.CreateFiles(("Archives/TEST.WAD", wad), ("Archives/TEST.HED", hed));
    }

    /// <summary>A media rule that claims WAD names, as a texture rule claims some archive names.</summary>
    /// <param name="fileName">A file name.</param>
    /// <returns>Texture for a WAD name.</returns>
    private static BrowseMedia WadAsTexture(string fileName) =>
        fileName.EndsWith(".wad", StringComparison.OrdinalIgnoreCase) ? BrowseMedia.Texture : BrowseMedia.None;

    /// <summary>How many archive entries a level lists below it, through its folders.</summary>
    /// <param name="level">An entered archive or one of its folders.</param>
    /// <returns>The number of entry nodes.</returns>
    private static int CountEntries(BrowseNode level) =>
        level.Children.Sum(static child => child.Origin is ArchiveEntryOrigin ? 1 : CountEntries(child));

    /// <summary>Collects progress reports on the reporting thread.</summary>
    private sealed class Reports : IProgress<string>
    {
        /// <summary>The reports in order.</summary>
        internal ConcurrentQueue<string> Items { get; } = new();

        /// <inheritdoc />
        public void Report(string value) => Items.Enqueue(value);
    }
}
