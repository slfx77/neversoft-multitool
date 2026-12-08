// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     The checks of Explore &gt; Assets (BMT's three-state tree checks): what checking a level checks, which texture
///     files an Extract selected reads for a checked set, and how checks carry over when an archive or a PSX opens.
/// </summary>
public sealed class FilesChecksTests
{
    /// <summary>
    ///     Checking a folder checks every entry listed under it, a listed PSX's textures included; clearing one texture
    ///     makes its PSX and the folder mixed, and the source's root is mixed while only part of it is checked.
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
        // The PSX, its two textures and the PNG are read by an export; the model and the unopened WAD are not.
        Assert.Equal(4, checks.CheckedCount);
        checks.Set(tree.First, false);
        Assert.Null(checks.StateOf(tree.Bank));
        Assert.Null(checks.StateOf(tree.Cd));
        Assert.True(checks.StateOf(tree.Second));
        Assert.Equal(2, checks.CheckedCount);
        // The highest checked nodes, which an export lists archives under: the PSX itself is mixed now.
        Assert.Equal([tree.Model, tree.Second, tree.Logo, tree.Wad], checks.CheckedBranches());
    }

    /// <summary>
    ///     Extract selected reads each checked texture file once, in tree order, with the Textures view's relative path:
    ///     a checked texture stands for its PSX, which is exported whole; a checked model adds nothing yet.
    /// </summary>
    [Fact]
    public async Task TheCheckedSetExportsEachTextureFileOnceInTreeOrder()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        Assert.Empty(checks.CaptureTextureFiles());
        checks.Set([tree.Psx, tree.Second, tree.Model, tree.Logo], true);
        var files = checks.CaptureTextureFiles();
        Assert.Equal([tree.Bank, tree.Logo, tree.Psx], files);
        Assert.Equal([Path.Combine("CD", "items.psx"), Path.Combine("CD", "logo.png"), "skater.psx"],
            files.Select(FilesTextureFiles.RelativePath));
        checks.Set(tree.Bank, true);
        Assert.Equal([tree.Bank, tree.Logo, tree.Psx], checks.CaptureTextureFiles());
        Assert.Equal([tree.Model, tree.Bank, tree.Logo, tree.Psx], checks.CheckedBranches());
        checks.Clear();
        Assert.Empty(checks.CaptureTextureFiles());
        Assert.Equal(0, checks.CheckedCount);
        Assert.False(checks.StateOf(tree.Root));
    }

    /// <summary>
    ///     A bitmap only the bitmap rules claim is counted and converted by the Bitmaps section; a PNG, which the texture
    ///     rules claim too, is exported with the textures, as Files previews it, and is never converted twice.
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
        // The PSX, its two textures, the two PNGs and the RLE; the model and the unopened WAD are not read.
        Assert.Equal(6, checks.CheckedCount);
        Assert.Equal([title], checks.CaptureBitmapFiles());
        Assert.Equal([tree.Bank, loading, tree.Logo], checks.CaptureTextureFiles());
        checks.Set(title, false);
        Assert.Empty(checks.CaptureBitmapFiles());
        Assert.Equal(5, checks.CheckedCount);
        checks.Set(title, true);
        checks.Retire();
        Assert.Empty(checks.CaptureBitmapFiles());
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
        Assert.Equal([tree.Bank], checks.CaptureTextureFiles());
        Assert.True(checks.Sync());
        Assert.NotSame(before, checks.Current);
        Assert.Equal(2, changes);
        Assert.True(checks.StateOf(entry));
        Assert.True(checks.StateOf(tree.Wad));
        Assert.True(checks.StateOf(tree.First));
        Assert.False(checks.StateOf(tree.Second));
        Assert.Equal([tree.Bank, entry], checks.CaptureTextureFiles());
        Assert.False(checks.Sync());
    }

    /// <summary>
    ///     A checked archive that an Extract opens first (a DS cart in the opened folder) can be extracted before it is
    ///     opened: it counts, though it captures nothing itself. Once open, its texture entries take its check instead.
    /// </summary>
    [Fact]
    public async Task ACheckedArchiveThatExtractOpensCountsBeforeItOpens()
    {
        await using var folder = BrowseTestFolder.Create();
        var tree = Sample.Create();
        var cart = Sample.Archive(tree.Root, "game.nds", BrowseMedia.None);
        tree.Root.SetChildren([tree.Psx, tree.Cd, cart]);
        var checks = new FilesChecks(await folder.OpenFolderAsync(TestContext.Current.CancellationToken), tree.Root);
        checks.Set(cart, true);
        Assert.Equal(1, checks.CheckedCount);
        Assert.Equal([cart], checks.CheckedBranches());
        Assert.Empty(checks.CaptureTextureFiles());
        var bank = Sample.Leaf(cart, "a.btx", BrowseMedia.Texture);
        cart.SetChildren([bank]);
        Assert.True(checks.Sync());
        Assert.Equal(1, checks.CheckedCount);
        Assert.Equal([bank], checks.CaptureTextureFiles());
    }

    /// <summary>
    ///     A texture file opened as an archive (a GBA cart showing its carved levels) is exported as itself while it is
    ///     checked whole, as the Textures view exported the cart; an entry checked alone is exported alone.
    /// </summary>
    [Fact]
    public async Task ATextureFileCheckedWholeIsExportedWithoutItsEntries()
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
        Assert.Equal([cart], checks.CaptureTextureFiles());
        checks.Set(level, false);
        Assert.Null(checks.StateOf(cart));
        Assert.Equal([model], checks.CaptureTextureFiles());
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
        Assert.Empty(checks.CaptureTextureFiles());
        Assert.Empty(checks.CheckedBranches());
        Assert.False(checks.Sync());
    }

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
