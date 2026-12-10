// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     The checks of Explore &gt; Assets (BMT's three-state tree checks): what checking a level checks, which files an
///     Extract writes for a checked set (each once, a member as its container, an archive as one file unless its
///     contents are asked for), which kinds are checked, and how checks carry over when an archive or a PSX opens.
/// </summary>
public sealed class FilesChecksTests(TestPaths paths)
{
    /// <summary>Every section converts and keeps nothing, so no file needs its header read.</summary>
    private static readonly FilesExtractionChoices ConvertEverything = new(ConvertTextures: true,
        KeepCommonTextures: false, ConvertBitmaps: true, KeepCommonBitmaps: false, ConvertAudio: true,
        ConvertVideos: true, ArchiveContents: false);

    /// <summary>
    ///     Checking a folder checks every entry listed under it, a listed PSX's textures included; clearing one texture
    ///     makes its PSX and the folder mixed, and the source's root is mixed while only part of it is checked. Every
    ///     node with bytes counts, the model and the unopened WAD included.
    /// </summary>
    [Fact]
    public async Task CheckingALevelChecksItsEntriesAndOneClearedEntryMakesItMixed()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(tree.Cd, true);
        Assert.All(new[] { tree.Cd, tree.Bank, tree.First, tree.Second, tree.Logo, tree.Wad, tree.Model },
            node => Assert.True(checks.StateOf(node)));
        Assert.Null(checks.StateOf(tree.Root));
        Assert.False(checks.StateOf(tree.Psx));
        // The model, the PSX and its two textures, the PNG and the WAD; the folder has no bytes.
        Assert.Equal(6, checks.CheckedCount);
        checks.Set(tree.First, false);
        Assert.Null(checks.StateOf(tree.Bank));
        Assert.Null(checks.StateOf(tree.Cd));
        Assert.True(checks.StateOf(tree.Second));
        // The cleared texture and its PSX, which is mixed now, no longer count.
        Assert.Equal(4, checks.CheckedCount);
        // The highest checked nodes, which Recursively extract archives opens under: the PSX itself is mixed now.
        Assert.Equal([tree.Model, tree.Second, tree.Logo, tree.Wad], checks.CheckedBranches());
    }

    /// <summary>
    ///     Extract writes each checked file once, in tree order: a checked texture stands for its PSX, which converts
    ///     whole with the Textures view's relative path, and a checked model is written as it is.
    /// </summary>
    [Fact]
    public async Task TheCheckedSetWritesEachFileOnceInTreeOrder()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        Assert.Empty(checks.CaptureFiles(false));
        checks.Set([tree.Psx, tree.Second, tree.Model, tree.Logo], true);
        var files = checks.CaptureFiles(false);
        Assert.Equal([tree.Model, tree.Bank, tree.Logo, tree.Psx], files);
        var split = Split(files);
        Assert.Equal([tree.Bank, tree.Logo, tree.Psx], split.Textures);
        Assert.Equal([tree.Model], split.Originals);
        Assert.Equal([Path.Combine("CD", "items.psx"), Path.Combine("CD", "logo.png"), "skater.psx"],
            split.Textures.Select(FilesTextureFiles.RelativePath));
        checks.Set(tree.Bank, true);
        Assert.Equal([tree.Model, tree.Bank, tree.Logo, tree.Psx], checks.CaptureFiles(false));
        Assert.Equal([tree.Model, tree.Bank, tree.Logo, tree.Psx], checks.CheckedBranches());
        checks.Clear();
        Assert.Empty(checks.CaptureFiles(false));
        Assert.Equal(0, checks.CheckedCount);
        Assert.False(checks.StateOf(tree.Root));
    }

    /// <summary>
    ///     A bitmap only the bitmap rules claim converts with the Bitmaps section; a PNG, which the texture rules claim
    ///     too, converts with the textures, as Files previews it, and is never converted twice.
    /// </summary>
    [Fact]
    public async Task ABitmapIsConvertedAndAPngGoesWithTheTextures()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var title = Sample.Leaf(tree.Cd, "title.rle", BrowseMedia.Bitmap);
        var loading = Sample.Leaf(tree.Cd, "loading.png", BrowseMedia.Texture | BrowseMedia.Bitmap);
        tree.Cd.SetChildren([tree.Wad, tree.Model, tree.Logo, tree.Bank, title, loading]);
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(tree.Cd, true);
        Assert.Equal(8, checks.CheckedCount);
        var split = Split(checks.CaptureFiles(false));
        Assert.Equal([title], split.Bitmaps);
        Assert.Equal([tree.Bank, loading, tree.Logo], split.Textures);
        Assert.Equal([tree.Model, tree.Wad], split.Originals);
        checks.Set(title, false);
        Assert.Empty(Split(checks.CaptureFiles(false)).Bitmaps);
        Assert.Equal(7, checks.CheckedCount);
        checks.Set(title, true);
        checks.Retire();
        Assert.Empty(checks.CaptureFiles(false));
    }

    /// <summary>
    ///     A checked folder gives its loose files and its unopened archive as one file each; a container checked whole
    ///     with its members is written once.
    /// </summary>
    [Fact]
    public async Task ACheckedFolderGivesItsFilesAndItsArchiveAsOneFile()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(tree.Cd, true);
        Assert.Equal([tree.Model, tree.Bank, tree.Logo, tree.Wad], checks.CaptureFiles(false));
        Assert.Equal([tree.Model, tree.Bank, tree.Logo, tree.Wad], checks.CaptureFiles(true));
    }

    /// <summary>One checked member gives its container once; two members of one container still give it once.</summary>
    [Fact]
    public async Task CheckedMembersGiveTheirContainerOnce()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(tree.Second, true);
        Assert.Equal([tree.Bank], checks.CaptureFiles(false));
        checks.Set(tree.First, true);
        Assert.Equal([tree.Bank], checks.CaptureFiles(false));
        Assert.Equal(FilesExtractionKinds.Texture, checks.CheckedKinds);
    }

    /// <summary>
    ///     An opened archive checked whole is one file, as BMT copies an archive; its entries are written instead only
    ///     when its contents are asked for, and a mixed archive gives only its checked entries.
    /// </summary>
    [Fact]
    public async Task AnArchiveIsOneFileUnlessMixedOrItsContentsAreAsked()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var picture = Sample.Leaf(tree.Wad, "a.png", BrowseMedia.Texture);
        var animation = Sample.Leaf(tree.Wad, "b.gif", BrowseMedia.Bitmap);
        tree.Wad.SetChildren([picture, animation]);
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(tree.Wad, true);
        Assert.Equal([tree.Wad], checks.CaptureFiles(false));
        Assert.Equal([picture, animation], checks.CaptureFiles(true));
        checks.Set(animation, false);
        Assert.Null(checks.StateOf(tree.Wad));
        Assert.Equal([picture], checks.CaptureFiles(false));
        Assert.Equal([picture], checks.CaptureFiles(true));
    }

    /// <summary>
    ///     A checked archive that opens checks its new entries once the checks are synced, and a mixed PSX keeps its own
    ///     checks; the tree pane then follows a new owner. Nothing changes until something has opened.
    /// </summary>
    [Fact]
    public async Task ACheckedArchiveThatOpensChecksItsNewEntriesAfterASync()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        var changes = 0;
        checks.Changed += (_, _) => changes++;
        checks.Set([tree.Wad, tree.First], true);
        Assert.Equal(1, changes);
        Assert.False(checks.Sync());
        var before = checks.Current;
        var entry = Sample.Leaf(tree.Wad, "a.png", BrowseMedia.Texture);
        tree.Wad.SetChildren([entry]);
        Assert.False(checks.StateOf(entry));
        Assert.Equal([tree.Bank, tree.Wad], checks.CaptureFiles(true));
        Assert.True(checks.Sync());
        Assert.NotSame(before, checks.Current);
        Assert.Equal(2, changes);
        Assert.True(checks.StateOf(entry));
        Assert.True(checks.StateOf(tree.Wad));
        Assert.True(checks.StateOf(tree.First));
        Assert.False(checks.StateOf(tree.Second));
        Assert.Equal([tree.Bank, tree.Wad], checks.CaptureFiles(false));
        Assert.Equal([tree.Bank, entry], checks.CaptureFiles(true));
        Assert.False(checks.Sync());
    }

    /// <summary>
    ///     A checked DS cart is one file before and after it opens; once open, Recursively extract archives writes its
    ///     entries instead.
    /// </summary>
    [Fact]
    public async Task ACheckedCartIsOneFileUntilItsContentsAreAsked()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var cart = Sample.Archive(tree.Root, "game.nds", BrowseMedia.None);
        tree.Root.SetChildren([tree.Psx, tree.Cd, cart]);
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(cart, true);
        Assert.Equal(1, checks.CheckedCount);
        Assert.Equal([cart], checks.CheckedBranches());
        Assert.Equal([cart], checks.CaptureFiles(true));
        var bank = Sample.Leaf(cart, "a.btx", BrowseMedia.Texture);
        cart.SetChildren([bank]);
        Assert.True(checks.Sync());
        Assert.Equal(2, checks.CheckedCount);
        Assert.Equal([cart], checks.CaptureFiles(false));
        Assert.Equal([bank], checks.CaptureFiles(true));
    }

    /// <summary>
    ///     A texture file opened as an archive (a GBA cart showing its carved levels) is written as itself while it is
    ///     checked whole, its contents asked for or not, as the Textures view exported the cart; an entry checked alone
    ///     is written alone.
    /// </summary>
    [Fact]
    public async Task ATextureFileCheckedWholeIsWrittenWithoutItsEntries()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var cart = Sample.Archive(tree.Root, "game.gba", BrowseMedia.Texture);
        var level = Sample.Leaf(cart, "0_a.lvl.gba", BrowseMedia.Texture);
        var model = Sample.Leaf(cart, "00_b.chr.gba", BrowseMedia.Texture);
        cart.SetChildren([level, model]);
        tree.Root.SetChildren([tree.Psx, tree.Cd, cart]);
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(cart, true);
        Assert.Equal([cart], checks.CaptureFiles(false));
        Assert.Equal([cart], checks.CaptureFiles(true));
        Assert.Equal(FilesExtractionKinds.Texture, checks.CheckedKinds);
        checks.Set(level, false);
        Assert.Null(checks.StateOf(cart));
        Assert.Equal([model], checks.CaptureFiles(false));
    }

    /// <summary>
    ///     With Recursively extract archives on, an Extract opens the checked WAD first; after the checks are synced,
    ///     the WAD's entries are written instead of the WAD, and with the box off the WAD is still one file.
    /// </summary>
    [Fact]
    public async Task OpenedArchiveContentsReplaceTheArchiveWhenAsked()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("title_h.zlb", [1, 2, 3]), ("logo.png", [4, 5]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD/CD.WAD", wad), ("CD/CD.HED", hed));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var checks = new FilesChecks(tree.Snapshot, tree.Root);
        checks.Set(tree.Root, true);
        Assert.Equal(["CD/CD.HED", "CD/CD.WAD"], checks.CaptureFiles(true).Select(static node => node.Path));
        await FilesTextureFiles.ListArchivesAsync(tree, tree.Root, null, token);
        Assert.True(checks.Sync());
        Assert.Equal(["CD/CD.HED", "CD/CD.WAD/logo.png", "CD/CD.WAD/title_h.zlb"],
            checks.CaptureFiles(true).Select(static node => node.Path));
        Assert.Equal(["CD/CD.HED", "CD/CD.WAD"], checks.CaptureFiles(false).Select(static node => node.Path));
    }

    [Fact]
    public async Task SelectingTheWholeSourceCapturesAudioInAnUnopenedNestedArchive()
    {
        var token = TestContext.Current.CancellationToken;
        var jar = BrowseTestArchives.Jar(("samples/tone.vag", [1, 2, 3]));
        var (wad, hed) = BrowseTestArchives.Wad(("inner.jar", jar));
        await using var folder = BrowseTestFolder.CreateFiles(("CD/CD.WAD", wad), ("CD/CD.HED", hed));
        await using var tree = await folder.LoadFolderTreeAsync(new BrowseClassifier([FilesAudioFiles.NameRule]), token);
        var checks = new FilesChecks(tree.Snapshot, tree.Root);
        checks.Set(tree.Root, true);
        Assert.Null(tree.Find("CD/CD.WAD/inner.jar/samples/tone.vag"));

        await FilesTextureFiles.ListArchivesAsync(tree, checks.Root, null, token);
        Assert.True(checks.Sync());
        var files = checks.CaptureFiles(archiveContents: true);
        var split = FilesExtractionRules.Split(files, ConvertEverything with { ArchiveContents = true },
            new Dictionary<BrowseNode, FilesFileFacts>());
        Assert.Equal("CD/CD.WAD/inner.jar/samples/tone.vag", Assert.Single(split.Audio).Path);
    }

    [Fact]
    public async Task SelectingTheWholeSourceReachesAudioInsideAnUnopenedRom()
    {
        const string retail = "Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)";
        var rom = paths.FindSampleFile(retail, "Tony Hawk's Pro Skater 2 (USA).z64");
        Assert.SkipWhen(rom is null, "Original THPS2 N64 ROM unavailable.");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(Path.GetDirectoryName(rom!)!), token);
        var classifier = new BrowseClassifier([FilesAudioFiles.NameRule]);
        await using var tree = await BrowseTree.LoadFolderAsync(session.Current!, classifier, token);
        var checks = new FilesChecks(tree.Snapshot, tree.Root);
        checks.Set(tree.Root, true);
        Assert.Empty(checks.CaptureFiles(archiveContents: true).Where(FilesAudioFiles.IsAudioFile));

        await FilesTextureFiles.ListArchivesAsync(tree, checks.Root, null, token);
        Assert.True(checks.Sync());
        var files = checks.CaptureFiles(archiveContents: true);
        var split = FilesExtractionRules.Split(files, ConvertEverything with { ArchiveContents = true },
            new Dictionary<BrowseNode, FilesFileFacts>());
        var bank = Assert.Single(split.Audio, node => node.Name.EndsWith(FilesAudioFiles.N64WaveBankSuffix,
            StringComparison.OrdinalIgnoreCase));
        Assert.IsType<ArchiveEntryOrigin>(bank.Origin);
        Assert.Contains(".z64/audio/", bank.Path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     The checked kinds follow every check and uncheck, which the Extraction page's sections follow, and are
    ///     counted again when an opened archive hands over a new owner; the WAD, checked whole, counts as one archive.
    /// </summary>
    [Fact]
    public async Task CheckedKindsFollowTheChecksAndASync()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        Assert.Equal(FilesExtractionKinds.None, checks.CheckedKinds);
        checks.Set(tree.Model, true);
        Assert.Equal(FilesExtractionKinds.None, checks.CheckedKinds);
        checks.Set(tree.Logo, true);
        Assert.Equal(FilesExtractionKinds.Texture, checks.CheckedKinds);
        checks.Set(tree.Wad, true);
        Assert.Equal(FilesExtractionKinds.Texture | FilesExtractionKinds.Archive, checks.CheckedKinds);
        checks.Set(tree.Logo, false);
        Assert.Equal(FilesExtractionKinds.Archive, checks.CheckedKinds);
        tree.Wad.SetChildren([Sample.Leaf(tree.Wad, "a.gif", BrowseMedia.Bitmap)]);
        Assert.True(checks.Sync());
        Assert.Equal(FilesExtractionKinds.Archive, checks.CheckedKinds);
        checks.Set(tree.Wad, false);
        Assert.Equal(FilesExtractionKinds.None, checks.CheckedKinds);
        checks.Set(tree.Logo, true);
        checks.Retire();
        Assert.Equal(FilesExtractionKinds.None, checks.CheckedKinds);
    }

    /// <summary>
    ///     An opened archive checked whole counts as one archive, as Extract writes it whole: its entries open no
    ///     section, an archive inside it included. Mixed, its checked entries count, as Extract then writes them;
    ///     checked whole again, it is one archive again. A new owner counts the same way.
    /// </summary>
    [Fact]
    public async Task AnArchiveCheckedWholeCountsAsOneArchive()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var picture = Sample.Leaf(tree.Wad, "a.png", BrowseMedia.Texture);
        var animation = Sample.Leaf(tree.Wad, "b.gif", BrowseMedia.Bitmap);
        var inner = Sample.Archive(tree.Wad, "MOVIES.WAD", BrowseMedia.None);
        tree.Wad.SetChildren([picture, animation, inner]);
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(tree.Wad, true);
        Assert.Equal(FilesExtractionKinds.Archive, checks.CheckedKinds);
        var clip = Sample.Leaf(inner, "intro.sfd", BrowseMedia.Video);
        var sound = Sample.Leaf(inner, "intro.vag", BrowseMedia.None);
        inner.SetChildren([clip, sound]);
        Assert.True(checks.Sync());
        Assert.True(checks.StateOf(clip));
        Assert.Equal(FilesExtractionKinds.Archive, checks.CheckedKinds);
        // Mixed, the WAD's checked entries count; the archive inside it, still checked whole, is one archive.
        checks.Set(picture, false);
        Assert.Null(checks.StateOf(tree.Wad));
        Assert.Equal(FilesExtractionKinds.Bitmap | FilesExtractionKinds.Archive, checks.CheckedKinds);
        checks.Set(sound, false);
        Assert.Null(checks.StateOf(inner));
        Assert.Equal(FilesExtractionKinds.Bitmap | FilesExtractionKinds.Video, checks.CheckedKinds);
        checks.Set(tree.Wad, true);
        Assert.Equal(FilesExtractionKinds.Archive, checks.CheckedKinds);
        Assert.Equal([tree.Wad], checks.CaptureFiles(false));
        checks.Set(tree.Wad, false);
        Assert.Equal(FilesExtractionKinds.None, checks.CheckedKinds);
    }

    /// <summary>
    ///     A check of audio alone shows the Audio section, so Convert audio is in view before an Extract uses it: a
    ///     stream checked alone counts as Audio, and so does one sound of a bank.
    /// </summary>
    [Fact]
    public async Task AnAudioOnlyCheckCountsAsAudio()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var stream = Sample.Leaf(tree.Cd, "COMPILED.XA", BrowseMedia.Audio);
        var voices = Sample.Leaf(tree.Cd, "shell.vab", BrowseMedia.Audio);
        var voice = Sample.Sound(voices, "shell_000");
        voices.Kind = BrowseNodeKind.Container;
        voices.SetChildren([voice]);
        tree.Cd.SetChildren([.. tree.Cd.Children, stream, voices]);
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(stream, true);
        Assert.Equal(FilesExtractionKinds.Audio, checks.CheckedKinds);
        checks.Set(stream, false);
        Assert.Equal(FilesExtractionKinds.None, checks.CheckedKinds);
        checks.Set(voice, true);
        Assert.Equal(FilesExtractionKinds.Audio, checks.CheckedKinds);
        checks.Set(voices, false);
        Assert.Equal(FilesExtractionKinds.None, checks.CheckedKinds);
    }

    /// <summary>
    ///     The tree pane reads the checks through the Files tree source: every row can be checked, a click commits
    ///     through the owner, a handover is seen after the source syncs, and a retired source offers nothing.
    /// </summary>
    [Fact]
    public async Task TheTreeSourceOffersTheChecksUntilRetired()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        var source = new FilesTreeSource(tree.Root, "Root", 4, false, () => tree.Root, checks);
        Assert.Same(checks.Current, source.Checks);
        Assert.True(source.CanCheck(tree.Root));
        Assert.True(source.CanCheck(tree.First));
        Assert.True(BrowserTreeChecks.Toggle(source.Checks, tree.Logo, true));
        Assert.True(checks.StateOf(tree.Logo));
        tree.Wad.SetChildren([Sample.Leaf(tree.Wad, "b.png", BrowseMedia.Texture)]);
        Assert.True(source.SyncChecks());
        Assert.Same(checks.Current, source.Checks);
        Assert.True(BrowserTreeChecks.StateOf(source.Checks, tree.Logo));
        source.Retire();
        Assert.Null(source.Checks);
        Assert.False(source.CanCheck(tree.Root));
        Assert.False(source.SyncChecks());
    }

    /// <summary>Once the source is replaced the checks hold nothing, and checking or capturing does nothing.</summary>
    [Fact]
    public async Task ARetiredSourceChecksNothing()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(tree.Logo, true);
        checks.Retire();
        Assert.Null(checks.Current);
        checks.Set(tree.Cd, true);
        checks.Clear();
        Assert.False(checks.StateOf(tree.Logo));
        Assert.Equal(0, checks.CheckedCount);
        Assert.Empty(checks.CaptureFiles(false));
        Assert.Empty(checks.CheckedBranches());
        Assert.Equal(FilesExtractionKinds.None, checks.CheckedKinds);
        Assert.False(checks.Sync());
    }

    /// <summary>Splits captured files with every section converting, so no file is probed.</summary>
    /// <param name="files">The captured files.</param>
    /// <returns>The split.</returns>
    private static FilesExtractionSplit Split(IReadOnlyList<BrowseNode> files) =>
        FilesExtractionRules.Split(files, ConvertEverything, new Dictionary<BrowseNode, FilesFileFacts>());

    /// <summary>
    ///     A folder source: Root/{CD/{board.ddm, items.psx (a listed texture bank with two textures), logo.png,
    ///     SKATE.WAD (not opened)}, skater.psx}.
    /// </summary>
    private sealed record Sample(BrowseNode Root, BrowseNode Cd, BrowseNode Bank, BrowseNode First, BrowseNode Second,
        BrowseNode Logo, BrowseNode Wad, BrowseNode Model, BrowseNode Psx)
    {
        /// <summary>Builds the tree with every level listed but the WAD.</summary>
        /// <returns>The tree's nodes.</returns>
        internal static Sample Create()
        {
            var root = new BrowseNode("Root", string.Empty, BrowseClassification.Folder, null, null,
                new SourceRootOrigin("test:"));
            var cd = new BrowseNode("CD", "CD", BrowseClassification.Folder, null, root, FolderOrigin.Instance);
            var bank = Leaf(cd, "items.psx", BrowseMedia.Texture);
            var first = Member(bank, "tex0");
            var second = Member(bank, "tex1");
            bank.Kind = BrowseNodeKind.Container;
            bank.SetChildren([first, second]);
            var logo = Leaf(cd, "logo.png", BrowseMedia.Texture);
            var wad = Archive(cd, "SKATE.WAD", BrowseMedia.None);
            var model = Leaf(cd, "board.ddm", BrowseMedia.Model);
            cd.SetChildren([wad, model, logo, bank]);
            var psx = Leaf(root, "skater.psx", BrowseMedia.Texture | BrowseMedia.Model);
            root.SetChildren([psx, cd]);
            return new Sample(root, cd, bank, first, second, logo, wad, model, psx);
        }

        /// <summary>A file listed under a level.</summary>
        /// <param name="parent">The level.</param>
        /// <param name="name">The file's name.</param>
        /// <param name="media">What its name claims.</param>
        /// <returns>The file, not yet adopted.</returns>
        internal static BrowseNode Leaf(BrowseNode parent, string name, BrowseMedia media)
        {
            var path = parent.Path.Length == 0 ? name : parent.Path + "/" + name;
            return new BrowseNode(name, path, new BrowseClassification(BrowseNodeKind.File, media, false), 1, parent,
                Of(path));
        }

        /// <summary>An archive listed under a level, not opened yet.</summary>
        /// <param name="parent">The level.</param>
        /// <param name="name">The archive's name.</param>
        /// <param name="media">What its name claims besides an archive.</param>
        /// <returns>The archive, not yet adopted.</returns>
        internal static BrowseNode Archive(BrowseNode parent, string name, BrowseMedia media)
        {
            var path = parent.Path.Length == 0 ? name : parent.Path + "/" + name;
            return new BrowseNode(name, path, new BrowseClassification(BrowseNodeKind.Archive, media, true), 4, parent,
                Of(path));
        }

        /// <summary>A sound listed under its bank.</summary>
        /// <param name="bank">The sound bank.</param>
        /// <param name="name">The sound's name.</param>
        /// <returns>The member, not yet adopted.</returns>
        internal static BrowseNode Sound(BrowseNode bank, string name) =>
            new(name, bank.Path + "/" + name,
                new BrowseClassification(BrowseNodeKind.Member, BrowseMedia.Audio, false), null, bank,
                Of(bank.Path + "/" + name));

        /// <summary>A texture listed under a container.</summary>
        /// <param name="container">The texture bank.</param>
        /// <param name="name">The texture's name.</param>
        /// <returns>The member, not yet adopted.</returns>
        private static BrowseNode Member(BrowseNode container, string name) =>
            new(name, container.Path + "/" + name,
                new BrowseClassification(BrowseNodeKind.Member, BrowseMedia.Texture, false), null, container,
                Of(container.Path + "/" + name));

        /// <summary>A listed entry of the made-up source.</summary>
        /// <param name="path">The entry's path.</param>
        /// <returns>The entry's origin.</returns>
        private static SourceEntryOrigin Of(string path) => new(new AssetReference("test:", path), null);
    }
}
