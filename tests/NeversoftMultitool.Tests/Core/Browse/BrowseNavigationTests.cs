// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     The Files rules for Shared's location and activator: what can be entered, what is opened first, what plays, and
///     where Up goes.
/// </summary>
public sealed class BrowseNavigationTests
{
    [Fact]
    public void UpAtRootReturnsNull()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        Assert.Null(location.GoUp());
        Assert.False(location.UpOffer.CanGoUp);
        Assert.Same(tree.Root, location.Current);
    }

    /// <summary>Up returns the level it left, which Files selects in the parent's listing.</summary>
    [Fact]
    public void UpReturnsTheLevelLeft()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        Assert.True(location.Enter(tree.Ps1));
        Assert.Same(tree.Ps1, location.GoUp());
        Assert.Same(tree.Psx, location.Current);
    }

    [Fact]
    public void EnterRejectsFile()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        Assert.False(location.Enter(tree.Model));
        Assert.Same(tree.Root, location.Current);
    }

    /// <summary>An unopened archive is not shown yet; the activator opens it first, so the location accepts it.</summary>
    [Fact]
    public void UnopenedArchiveIsOpenedBeforeItIsShown()
    {
        var tree = SmallTree.Create();
        Assert.True(tree.Archive.IsEnterable);
        Assert.False(BrowseNavigation.CanShow(tree.Archive));
        Assert.True(BrowseNavigation.CanOpen(tree.Archive));
        Assert.True(BrowseNavigation.CanEnter(tree.Archive));
        Assert.False(BrowseNavigation.CanOpen(tree.Psx));
        Assert.False(BrowseNavigation.CanEnter(tree.Model));
    }

    /// <summary>B1: a loose file whose name is an archive name stays a media file but is tried as an archive.</summary>
    [Fact]
    public void LooseFileWithArchiveNameCanBeOpened()
    {
        var tree = SmallTree.Create();
        Assert.Equal(BrowseNodeKind.File, tree.Cart.Kind);
        Assert.True(BrowseNavigation.CanOpen(tree.Cart));
        Assert.False(BrowseNavigation.CanOpen(tree.Model));
    }

    /// <summary>An archive that did not open is not tried again and is no level.</summary>
    [Fact]
    public void FailedArchiveIsNotOpenedAgain()
    {
        var tree = SmallTree.Create();
        tree.Archive.SetPending(BrowseChildState.Failed, DocumentText.Raw("broken"));
        Assert.False(BrowseNavigation.CanOpen(tree.Archive));
        Assert.False(BrowseNavigation.CanEnter(tree.Archive));
    }

    /// <summary>
    ///     Which failed opens the view reports: an archive that did not open, and any error; not a texture or cart
    ///     whose archive name only did not open.
    /// </summary>
    [Fact]
    public void FailureIsReportedUnlessAMediaFileJustDidNotOpen()
    {
        var tree = SmallTree.Create();
        Assert.False(BrowseNavigation.ReportsFailure(tree.Archive));
        Fail(tree.Archive);
        Assert.True(BrowseNavigation.ReportsFailure(tree.Archive));
        Fail(tree.Cart);
        Assert.False(BrowseNavigation.ReportsFailure(tree.Cart));
        var broken = SmallTree.Create().Cart;
        broken.SetPending(BrowseChildState.Failed, DocumentText.Raw("broken"));
        Assert.True(BrowseNavigation.ReportsFailure(broken));
    }

    [Fact]
    public void DisplayPathStartsWithRootName()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        Assert.True(location.Enter(tree.Ps1));
        Assert.Equal("Root/Psx/Ps1", location.DisplayPath);
        Assert.Equal([tree.Root, tree.Psx, tree.Ps1], location.Trail);
    }

    [Fact]
    public void UpOfferNamesTheParent()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        Assert.True(location.Enter(tree.Ps1));
        Assert.True(location.UpOffer.CanGoUp);
        Assert.Same(tree.Psx, location.UpOffer.Destination);
        Assert.Equal("Psx", location.UpOffer.DestinationName);
    }

    [Fact]
    public async Task ActivatorEntersFolder()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        var opened = new List<BrowseNode>();
        using var activator = BrowseNavigation.CreateActivator(location, OpenWith(opened, Load));
        Assert.Equal(BrowserActivationOutcome.Entered, await activator.ActivateAsync(tree.Psx));
        Assert.Same(tree.Psx, location.Current);
        Assert.Empty(opened);
    }

    /// <summary>Audio and video play on activation; a plain file and an archive that did not open do nothing.</summary>
    [Fact]
    public async Task ActivatorPlaysAudioAndLeavesOtherFiles()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        var opened = new List<BrowseNode>();
        using var activator = BrowseNavigation.CreateActivator(location, OpenWith(opened, Load));
        tree.Archive.SetPending(BrowseChildState.Failed, DocumentText.Raw("broken"));
        Assert.Equal(BrowserActivationOutcome.Play, await activator.ActivateAsync(tree.Audio));
        Assert.Equal(BrowserActivationOutcome.None, await activator.ActivateAsync(tree.Model));
        Assert.Equal(BrowserActivationOutcome.None, await activator.ActivateAsync(tree.Archive));
        Assert.Same(tree.Root, location.Current);
        Assert.Empty(opened);
    }

    /// <summary>Double-clicking an archive runs the open step once, then enters it with its new children.</summary>
    [Fact]
    public async Task ActivatorOpensArchiveThenEntersIt()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        var opened = new List<BrowseNode>();
        using var activator = BrowseNavigation.CreateActivator(location, OpenWith(opened, Load));
        Assert.Equal(BrowserActivationOutcome.Entered, await activator.ActivateAsync(tree.Archive));
        Assert.Same(tree.Archive, location.Current);
        Assert.Equal([tree.Archive], opened);
        Assert.Equal("inner.bin", Assert.Single(tree.Archive.Children).Name);
        Assert.Same(tree.Archive, location.GoUp());
        Assert.Equal(BrowserActivationOutcome.Entered, await activator.ActivateAsync(tree.Archive));
        Assert.Single(opened);
    }

    /// <summary>An archive that does not open is declined: Files keeps the level and previews the node instead.</summary>
    [Fact]
    public async Task ActivatorDeclinesArchiveThatDidNotOpen()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        var opened = new List<BrowseNode>();
        using var activator = BrowseNavigation.CreateActivator(location, OpenWith(opened, Fail));
        Assert.Equal(BrowserActivationOutcome.Declined, await activator.ActivateAsync(tree.Archive));
        Assert.Same(tree.Root, location.Current);
        Assert.Equal(BrowseChildState.Failed, tree.Archive.ChildState);
        Assert.Equal(BrowserActivationOutcome.None, await activator.ActivateAsync(tree.Archive));
        Assert.Single(opened);
    }

    /// <summary>A cancel (leaving Files, Up, a newer activation) supersedes the open; it can be opened again.</summary>
    [Fact]
    public async Task CancelSupersedesOpenInProgress()
    {
        var tree = SmallTree.Create();
        var location = BrowseNavigation.CreateLocation(tree.Root);
        using var activator = BrowseNavigation.CreateActivator(location, static async (node, token) =>
        {
            node.SetPending(BrowseChildState.Loading);
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            finally
            {
                node.SetPending(BrowseChildState.NotLoaded);
            }
        });
        var activation = activator.ActivateAsync(tree.Archive);
        Assert.Same(tree.Archive, activator.Opening);
        activator.Cancel();
        Assert.Equal(BrowserActivationOutcome.Superseded, await activation);
        Assert.Same(tree.Root, location.Current);
        Assert.Equal(BrowseChildState.NotLoaded, tree.Archive.ChildState);
        Assert.True(BrowseNavigation.CanOpen(tree.Archive));
    }

    /// <summary>An open step that records every node it opens and settles it.</summary>
    /// <param name="opened">Receives each opened node.</param>
    /// <param name="settle">Loads the node or records a failure.</param>
    /// <returns>The open step.</returns>
    private static Func<BrowseNode, CancellationToken, Task> OpenWith(List<BrowseNode> opened,
        Action<BrowseNode> settle) =>
        (node, _) =>
        {
            opened.Add(node);
            settle(node);
            return Task.CompletedTask;
        };

    /// <summary>Loads one made-up entry under an archive, as an open that succeeded.</summary>
    /// <param name="node">The archive node.</param>
    private static void Load(BrowseNode node)
    {
        var entry = new BrowseNode("inner.bin", node.Path + "/inner.bin",
            new BrowseClassification(BrowseNodeKind.File, BrowseMedia.None, false), 1, node,
            new SourceEntryOrigin(new AssetReference("test:", "inner.bin"), null));
        node.SetChildren([entry]);
    }

    /// <summary>Records a failure, as an archive name that did not open.</summary>
    /// <param name="node">The archive node.</param>
    private static void Fail(BrowseNode node)
    {
        node.Kind = BrowseNodeKind.File;
        node.SetPending(BrowseChildState.Failed, BrowseTree.NotAnArchive);
    }

    /// <summary>A hand-made tree: Root/{Psx/Ps1/bits.psx, CD.WAD, song.wav, game.gba}.</summary>
    private sealed record SmallTree(BrowseNode Root, BrowseNode Psx, BrowseNode Ps1, BrowseNode Model,
        BrowseNode Archive, BrowseNode Audio, BrowseNode Cart)
    {
        /// <summary>Builds the tree with loaded folders and an unopened archive.</summary>
        /// <returns>The tree's nodes.</returns>
        internal static SmallTree Create()
        {
            var root = new BrowseNode("Root", string.Empty, BrowseClassification.Folder, null, null,
                new SourceRootOrigin("test:"));
            var psx = new BrowseNode("Psx", "Psx", BrowseClassification.Folder, null, root, FolderOrigin.Instance);
            var ps1 = new BrowseNode("Ps1", "Psx/Ps1", BrowseClassification.Folder, null, psx, FolderOrigin.Instance);
            var model = new BrowseNode("bits.psx", "Psx/Ps1/bits.psx",
                new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Model, false), 5, ps1,
                Entry("Psx/Ps1/bits.psx"));
            var archive = new BrowseNode("CD.WAD", "CD.WAD",
                new BrowseClassification(BrowseNodeKind.Archive, BrowseMedia.None, true), 4, root, Entry("CD.WAD"));
            var audio = new BrowseNode("song.wav", "song.wav",
                new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Audio, false), 6, root, Entry("song.wav"));
            var cart = new BrowseNode("game.gba", "game.gba",
                new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Level, true), 8, root, Entry("game.gba"));
            ps1.SetChildren([model]);
            psx.SetChildren([ps1]);
            root.SetChildren([psx, archive, audio, cart]);
            return new SmallTree(root, psx, ps1, model, archive, audio, cart);
        }

        /// <summary>A listed entry of the made-up source.</summary>
        /// <param name="path">The entry's path.</param>
        /// <returns>The entry's origin.</returns>
        private static SourceEntryOrigin Entry(string path) => new(new AssetReference("test:", path), null);
    }
}
