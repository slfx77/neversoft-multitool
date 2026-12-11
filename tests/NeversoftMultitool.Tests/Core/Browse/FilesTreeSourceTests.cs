// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     The Files tree as the asset tree pane shows it: which rows have an expander, what picking a row lists in the
///     gallery (BMT's rule: a leaf shows its folder), what Open archive opens, and that a retired opening answers for
///     nothing.
/// </summary>
public sealed class FilesTreeSourceTests
{
    [Fact]
    public void ShowsTheWholeSourceUnfilteredWithoutChecks()
    {
        var tree = SmallTree.Create();
        var source = Source(tree, startsExpanded: true);
        Assert.Same(tree.Root, source.Root);
        Assert.True(source.StartsExpanded);
        Assert.Equal("Root", source.SourceLabel);
        Assert.Equal(7, source.FileCount);
        Assert.Equal(source.FileCount, source.ShownFileCount);
        Assert.Null(source.Checks);
        Assert.False(source.CanCheck(tree.Root));
        Assert.False(source.CanCheck(tree.Model));
    }

    /// <summary>
    ///     Every child of a level is listed in display order (folders first, then natural name order), files included;
    ///     an unopened archive lists nothing yet.
    /// </summary>
    [Fact]
    public void ListsEveryChildOfALevelAndNothingOfAnUnopenedArchive()
    {
        var tree = SmallTree.Create();
        var source = Source(tree);
        Assert.Equal([tree.Empty, tree.Psx, tree.Archive, tree.Cart, tree.Bank, tree.Texture], source.Children(tree.Root));
        Assert.Equal([tree.Model], source.Children(tree.Psx));
        Assert.Empty(source.Children(tree.Archive));
        Assert.Empty(source.Children(tree.Model));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0, null)]
    [InlineData(1, "1 member")]
    [InlineData(1234, "1,234 members")]
    public void MetadataCountLeavesAnUnopenedArchiveUnopened(int? count, string? detail)
    {
        var tree = SmallTree.Create();
        var source = new FilesTreeSource(tree.Root, "Root", 7, true, () => tree.Root, null)
        {
            CountStrings = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"))
        };
        tree.Archive.MemberCount = count;

        Assert.Equal(detail, source.Detail(tree.Archive));
        Assert.True(source.HasChildren(tree.Archive));
        Assert.Empty(source.Children(tree.Archive));
    }

    /// <summary>
    ///     A level with children, an unopened archive and an unlisted container (a PSX) get an expander; an empty folder,
    ///     a plain file and a file that only has an archive name (a GBA cart) do not.
    /// </summary>
    [Fact]
    public void ExpandersShowForLevelsWithChildrenAndUnopenedContainers()
    {
        var tree = SmallTree.Create();
        var source = Source(tree);
        Assert.True(source.HasChildren(tree.Root));
        Assert.True(source.HasChildren(tree.Psx));
        Assert.False(source.HasChildren(tree.Empty));
        Assert.True(source.HasChildren(tree.Archive));
        Assert.True(source.HasChildren(tree.Bank));
        Assert.False(source.HasChildren(tree.Cart));
        Assert.False(source.HasChildren(tree.Texture));
        Assert.False(source.HasChildren(tree.Model));
    }

    /// <summary>An opened archive lists its entries; one that did not open loses its expander and becomes a leaf.</summary>
    [Fact]
    public void AnOpenSettlesTheExpander()
    {
        var tree = SmallTree.Create();
        var source = Source(tree);
        var entry = Entry(tree.Archive, "inner.bin");
        tree.Archive.SetChildren([entry]);
        Assert.True(source.HasChildren(tree.Archive));
        Assert.Equal([entry], source.Children(tree.Archive));
        Assert.True(source.IsLevel(tree.Archive));

        var broken = SmallTree.Create();
        broken.Archive.Kind = BrowseNodeKind.File;
        broken.Archive.SetPending(BrowseChildState.Failed, BrowseTree.NotAnArchive);
        var brokenSource = Source(broken);
        Assert.False(brokenSource.HasChildren(broken.Archive));
        Assert.Equal((broken.Root, (BrowseNode?)broken.Archive), FilesTreeSource.Pick(broken.Archive));
    }

    /// <summary>
    ///     A claimed file whose archive open only showed it is no archive keeps its expander: its members are listed
    ///     next. With fewer than two members it stays a file.
    /// </summary>
    [Fact]
    public void AClaimedFileKeepsItsExpanderUntilItsMembersAreListed()
    {
        var tree = SmallTree.Create();
        var source = Source(tree);
        tree.Bank.SetPending(BrowseChildState.Failed, BrowseTree.NotAnArchive);
        Assert.True(source.HasChildren(tree.Bank));
        Assert.Equal((tree.Bank, (BrowseNode?)null), FilesTreeSource.Pick(tree.Bank));
        tree.Bank.SetPending(BrowseChildState.Failed, BrowseMemberLevels.NotAContainer);
        Assert.False(source.HasChildren(tree.Bank));
        Assert.Equal((tree.Root, (BrowseNode?)tree.Bank), FilesTreeSource.Pick(tree.Bank));
    }

    /// <summary>
    ///     Picking lists a level itself, opens an unopened archive or container first, and shows any other node in its
    ///     folder's listing, selected there (BMT: a leaf shows its folder).
    /// </summary>
    [Fact]
    public void PickListsLevelsAndContainersAndShowsFilesInTheirFolder()
    {
        var tree = SmallTree.Create();
        Assert.Equal((tree.Root, (BrowseNode?)null), FilesTreeSource.Pick(tree.Root));
        Assert.Equal((tree.Psx, (BrowseNode?)null), FilesTreeSource.Pick(tree.Psx));
        Assert.Equal((tree.Empty, (BrowseNode?)null), FilesTreeSource.Pick(tree.Empty));
        Assert.Equal((tree.Archive, (BrowseNode?)null), FilesTreeSource.Pick(tree.Archive));
        Assert.Equal((tree.Bank, (BrowseNode?)null), FilesTreeSource.Pick(tree.Bank));
        Assert.Equal((tree.Psx, (BrowseNode?)tree.Model), FilesTreeSource.Pick(tree.Model));
        Assert.Equal((tree.Root, (BrowseNode?)tree.Cart), FilesTreeSource.Pick(tree.Cart));
        Assert.Equal((tree.Root, (BrowseNode?)tree.Texture), FilesTreeSource.Pick(tree.Texture));
    }

    /// <summary>A listed container is a level: picking it lists its members.</summary>
    [Fact]
    public void AListedContainerIsALevel()
    {
        var tree = SmallTree.Create();
        var source = Source(tree);
        var first = Entry(tree.Bank, "first", BrowseNodeKind.Member);
        var second = Entry(tree.Bank, "second", BrowseNodeKind.Member);
        tree.Bank.Kind = BrowseNodeKind.Container;
        tree.Bank.AdoptOrderedChildren([second, first]);
        Assert.True(source.IsLevel(tree.Bank));
        Assert.Equal([second, first], source.Children(tree.Bank));
        Assert.Equal((tree.Bank, (BrowseNode?)null), FilesTreeSource.Pick(tree.Bank));
        Assert.Equal((tree.Bank, (BrowseNode?)first), FilesTreeSource.Pick(first));
    }

    /// <summary>
    ///     Open archive and a double-click open what the gallery's double-click opens, a cart included, but not a row
    ///     whose open is already running.
    /// </summary>
    [Fact]
    public void OpenArchiveOpensWhatTheGalleryWouldOpen()
    {
        var tree = SmallTree.Create();
        var source = Source(tree);
        Assert.True(source.CanOpen(tree.Archive));
        Assert.True(source.CanOpen(tree.Bank));
        Assert.True(source.CanOpen(tree.Cart));
        Assert.False(source.CanOpen(tree.Psx));
        Assert.False(source.CanOpen(tree.Texture));
        tree.Archive.SetPending(BrowseChildState.Loading);
        Assert.False(source.CanOpen(tree.Archive));
        Assert.True(source.HasChildren(tree.Archive));
        tree.Cart.SetPending(BrowseChildState.Failed, DocumentText.Raw("broken"));
        Assert.False(source.CanOpen(tree.Cart));
    }

    /// <summary>Up one level goes from the level the gallery lists; a retired opening answers for nothing.</summary>
    [Fact]
    public void FollowsTheListedLevelUntilRetired()
    {
        var tree = SmallTree.Create();
        BrowseNode? listed = tree.Psx;
        var source = new FilesTreeSource(tree.Root, "Root", 7, false, () => listed, null);
        Assert.Same(tree.Psx, source.ListedLevel);
        listed = null;
        Assert.Null(source.ListedLevel);
        Assert.True(source.Contains(tree.Model));
        Assert.False(source.Contains(SmallTree.Create().Model));
        Assert.Same(tree.Psx, source.Parent(tree.Model));
        Assert.Null(source.Parent(tree.Root));
        Assert.Equal("bits.psx", source.Name(tree.Model));
        source.Retire();
        listed = tree.Psx;
        Assert.False(source.Contains(tree.Model));
        Assert.Null(source.ListedLevel);
        Assert.False(source.CanOpen(tree.Archive));
    }

    /// <summary>The source over a hand-made tree without checks, its root closed unless asked.</summary>
    /// <param name="tree">The tree.</param>
    /// <param name="startsExpanded">Whether the root row starts open.</param>
    /// <returns>The source.</returns>
    private static FilesTreeSource Source(SmallTree tree, bool startsExpanded = false) =>
        new(tree.Root, "Root", 7, startsExpanded, () => tree.Root, null);

    /// <summary>A listed entry under a node of the made-up source.</summary>
    /// <param name="parent">The entry's parent.</param>
    /// <param name="name">Its name.</param>
    /// <param name="kind">Its kind.</param>
    /// <returns>The entry, not yet adopted.</returns>
    private static BrowseNode Entry(BrowseNode parent, string name, BrowseNodeKind kind = BrowseNodeKind.File) =>
        new(name, parent.Path + "/" + name, new BrowseClassification(kind, BrowseMedia.None, false), 1, parent,
            new SourceEntryOrigin(new AssetReference("test:", parent.Path + "/" + name), null));

    /// <summary>Claims every file and lists nothing; these tests never list members.</summary>
    private sealed class ClaimingProvider : IBrowseMemberProvider
    {
        /// <inheritdoc />
        public bool Claims(string fileName, BrowseMedia media) => true;

        /// <inheritdoc />
        public IReadOnlyList<BrowseMemberRow> List(BrowseMemberRequest request, CancellationToken cancellationToken) =>
            [];
    }

    /// <summary>A hand-made tree: Root/{Psx/bits.psx, Empty, CD.WAD, items.psx, game.gba, logo.png}.</summary>
    private sealed record SmallTree(BrowseNode Root, BrowseNode Psx, BrowseNode Model, BrowseNode Empty,
        BrowseNode Archive, BrowseNode Bank, BrowseNode Cart, BrowseNode Texture)
    {
        /// <summary>Builds the tree with loaded folders, an unopened archive and an unlisted texture bank.</summary>
        /// <returns>The tree's nodes.</returns>
        internal static SmallTree Create()
        {
            var root = new BrowseNode("Root", string.Empty, BrowseClassification.Folder, null, null,
                new SourceRootOrigin("test:"));
            var psx = new BrowseNode("Psx", "Psx", BrowseClassification.Folder, null, root, FolderOrigin.Instance);
            var model = new BrowseNode("bits.psx", "Psx/bits.psx",
                new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Model, false), 5, psx, Of("Psx/bits.psx"));
            var empty = new BrowseNode("Empty", "Empty", BrowseClassification.Folder, null, root, FolderOrigin.Instance);
            var archive = new BrowseNode("CD.WAD", "CD.WAD",
                new BrowseClassification(BrowseNodeKind.Archive, BrowseMedia.None, true), 4, root, Of("CD.WAD"));
            var bank = new BrowseNode("items.psx", "items.psx",
                new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Texture, false, new ClaimingProvider()), 9,
                root, Of("items.psx"));
            var cart = new BrowseNode("game.gba", "game.gba",
                new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Level, true), 8, root, Of("game.gba"));
            var texture = new BrowseNode("logo.png", "logo.png",
                new BrowseClassification(BrowseNodeKind.File, BrowseMedia.Texture, false), 3, root, Of("logo.png"));
            psx.SetChildren([model]);
            empty.SetChildren([]);
            root.SetChildren([psx, empty, archive, bank, cart, texture]);
            return new SmallTree(root, psx, model, empty, archive, bank, cart, texture);
        }

        /// <summary>A listed entry of the made-up source.</summary>
        /// <param name="path">The entry's path.</param>
        /// <returns>The entry's origin.</returns>
        private static SourceEntryOrigin Of(string path) => new(new AssetReference("test:", path), null);
    }
}
