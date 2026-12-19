// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>What a Files level lists, with and without Include subfolders, and the Folder column and type census.</summary>
public sealed class FilesListingTests
{
    [Fact]
    public async Task WithoutSubfoldersListsOnlyDirectChildren()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        Assert.Equal(["Archives", "Psx", "Rle", "readme.txt"],
            FilesListing.Build(tree.Root, false, token).Select(static node => node.Name));
    }

    /// <summary>Immediate children first, then each subfolder's files depth first. Archives keep a file row.</summary>
    [Fact]
    public async Task WithSubfoldersListsFilesInOriginalStructureOrder()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        Assert.Equal(
            ["Archives", "Psx", "Rle", "readme.txt", "CD.WAD", "bits.psx", "items2.psx", "items10.psx", "legal.rle"],
            FilesListing.Build(tree.Root, true, token).Select(static node => node.Name));
    }

    /// <summary>The Folder column is relative to the level: empty for its own children.</summary>
    [Fact]
    public async Task FoldersAreRelativeToTheLevel()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var atRoot = FilesListing.Create(tree.Root, true, token);
        Assert.Equal(["", "", "", "", "Archives", "Psx/Ps1", "Psx/Ps1", "Psx/Ps1", "Rle"], atRoot.Folders);
        var psx = tree.Find("Psx")!;
        var atPsx = FilesListing.Create(psx, true, token);
        Assert.Equal(["Ps1", "bits.psx", "items2.psx", "items10.psx"], atPsx.Nodes.Select(static node => node.Name));
        Assert.Equal(["", "Ps1", "Ps1", "Ps1"], atPsx.Folders);
    }

    [Fact]
    public async Task HasSubfolderOnlyWhereAFolderChildExists()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        Assert.True(FilesListing.HasSubfolder(tree.Root));
        Assert.True(FilesListing.Create(tree.Find("Psx")!, false, token).HasSubfolder);
        Assert.False(FilesListing.HasSubfolder(tree.Find("Psx/Ps1")!));
    }

    /// <summary>A selection is kept across a change of Include subfolders only when the level still lists it.</summary>
    [Fact]
    public async Task IsListedFollowsIncludeSubfolders()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var bits = tree.Find("Psx/Ps1/bits.psx")!;
        Assert.False(FilesListing.IsListed(tree.Root, bits, false));
        Assert.True(FilesListing.IsListed(tree.Root, bits, true));
        Assert.False(FilesListing.IsListed(tree.Root, tree.Find("Psx/Ps1")!, true));
        Assert.True(FilesListing.IsListed(tree.Root, tree.Find("Psx")!, false));
        Assert.True(FilesListing.IsListed(tree.Root, tree.Find("Psx")!, true));
        Assert.True(FilesListing.IsListed(tree.Root, tree.Find("readme.txt")!, false));
        Assert.True(FilesListing.IsListed(tree.Root, tree.Find("Archives/CD.WAD")!, true));
    }

    /// <summary>The census counts the rows listed now, each under every row it belongs to, in row order.</summary>
    [Fact]
    public async Task CreateCountsTheListedRows()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(BrowseClassifierTests.WithTextureRule, token);
        var all = FilesListing.Create(tree.Root, true, token);
        Assert.Equal(
            [("folder", 3L), ("archive", 1L), ("model", 3L), ("texture", 3L), ("image", 1L), ("other", 1L)],
            all.Options.Select(static option => (option.Id, option.Count)));
        var own = FilesListing.Create(tree.Root, false, token);
        Assert.Equal([("folder", 3L), ("other", 1L)], own.Options.Select(static option => (option.Id, option.Count)));
        Assert.False(own.IncludeSubfolders);
        Assert.Same(tree.Root, own.Level);
    }

    [Fact]
    public async Task CanceledListingThrows()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        Assert.ThrowsAny<OperationCanceledException>(() => FilesListing.Create(tree.Root, true, canceled.Token));
    }
}
