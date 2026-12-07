// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>The Files tree of a folder or archive source, listed through a real browser session.</summary>
public sealed class BrowseTreeTests
{
    [Fact]
    public async Task BuildsFoldersFromRelativePaths()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        Assert.Equal(BrowseNodeKind.Folder, tree.Root.Kind);
        Assert.Equal(["Archives", "Psx", "Rle", "readme.txt"], tree.Root.Children.Select(static node => node.Name));
        var ps1 = Assert.Single(tree.Find("Psx")!.Children);
        Assert.Equal("Ps1", ps1.Name);
        Assert.Equal("Psx/Ps1", ps1.Path);
        Assert.True(ps1.IsFolder);
        Assert.Same(tree.Find("Psx"), ps1.Parent);
        Assert.Equal(BrowseChildState.Loaded, ps1.ChildState);
        Assert.Equal(6, tree.FileCount);
    }

    /// <summary>Folders come first, then natural name order: items2 before items10.</summary>
    [Fact]
    public async Task SortsFoldersFirstThenNaturalName()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        Assert.Equal(["bits.psx", "items2.psx", "items10.psx"],
            tree.Find("Psx/Ps1")!.Children.Select(static node => node.Name));
    }

    [Fact]
    public async Task RootIsNamedAfterTheFolder()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        Assert.Equal(folder.Name, tree.Root.Name);
        Assert.Equal(string.Empty, tree.Root.Path);
        Assert.Null(tree.Root.Parent);
        Assert.Equal(new SourceRootOrigin(tree.Snapshot.Source.Id), tree.Root.Origin);
    }

    /// <summary>Paths use either separator and ignore surrounding slashes; the empty path is the root.</summary>
    [Fact]
    public async Task FindReturnsNodeByPath()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var bits = tree.Find("Psx\\Ps1\\bits.psx");
        Assert.NotNull(bits);
        Assert.Same(bits, tree.Find("/Psx/Ps1/bits.psx/"));
        Assert.Same(tree.Root, tree.Find(string.Empty));
        Assert.Null(tree.Find("Psx/missing.psx"));
    }

    /// <summary>Files carry the listed size and their exact entry; folders have neither.</summary>
    [Fact]
    public async Task FilesKeepListedSizeAndEntry()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var legal = tree.Find("Rle/legal.rle")!;
        Assert.Equal(8, legal.Size);
        var origin = Assert.IsType<SourceEntryOrigin>(legal.Origin);
        Assert.Equal("Rle/legal.rle", origin.Reference.Path);
        Assert.Equal(tree.Snapshot.Source.Id, origin.Reference.SourceId);
        Assert.Equal(Path.Combine(folder.Root, "Rle", "legal.rle"), origin.Provenance);
        var rle = tree.Find("Rle")!;
        Assert.Null(rle.Size);
        Assert.Same(FolderOrigin.Instance, rle.Origin);
    }

    /// <summary>Names are classified while listing: an archive name is an unopened archive until it is opened.</summary>
    [Fact]
    public async Task ArchiveNamesAreUnopenedArchives()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/CD.WAD")!;
        Assert.Equal(BrowseNodeKind.Archive, wad.Kind);
        Assert.Equal(BrowseChildState.NotLoaded, wad.ChildState);
        Assert.Empty(wad.Children);
        Assert.Equal(BrowseMedia.Model, tree.Find("Psx/Ps1/bits.psx")!.Media);
    }

    /// <summary>B6: a plain file opened as the source lists exactly that file.</summary>
    [Fact]
    public async Task ArchiveSourceOverPlainFileListsThatFile()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("fixture.rom", 2));
        var snapshot = await folder.OpenArchiveAsync("fixture.rom", token);
        await using var tree = await BrowseTree.LoadArchiveAsync(snapshot, new BrowseClassifier(), token);
        Assert.Equal(BrowseNodeKind.Archive, tree.Root.Kind);
        Assert.Equal("fixture.rom", tree.Root.Name);
        var file = Assert.Single(tree.Root.Children);
        Assert.Equal("fixture.rom", file.Name);
        Assert.Equal(BrowseNodeKind.File, file.Kind);
        Assert.Equal(2, file.Size);
        Assert.Same(tree.Root, file.Parent);
        Assert.Equal(1, tree.FileCount);
    }

    /// <summary>
    ///     An archive source is entered at once: its entries under the folders their paths name, each read from the
    ///     archive itself. An entry with an archive name that is no archive is a file (C7), not a level to open.
    /// </summary>
    [Fact]
    public async Task ArchiveSourceListsRootEntriesUnderFolders()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("data/one.bin", [1]), ("data/two.bin", [2, 3]),
            ("top.txt", [4]), ("inner.pre", [5, 6, 7]));
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await using var tree = await BrowseTree.LoadArchiveAsync(session.Current!, new BrowseClassifier(), token);
        Assert.Equal("TEST.WAD", tree.Root.Name);
        Assert.Equal(BrowseNodeKind.Archive, tree.Root.Kind);
        Assert.Equal(BrowseChildState.Loaded, tree.Root.ChildState);
        Assert.Equal(["data", "inner.pre", "top.txt"], tree.Root.Children.Select(static node => node.Name));
        Assert.Equal(["one.bin", "two.bin"], tree.Find("data")!.Children.Select(static node => node.Name));
        var inner = tree.Find("inner.pre")!;
        Assert.Equal(BrowseNodeKind.File, inner.Kind);
        Assert.True(inner.HasArchiveName);
        Assert.False(BrowseNavigation.CanEnter(inner));
        var origin = Assert.IsType<ArchiveEntryOrigin>(tree.Find("data/two.bin")!.Origin);
        Assert.Equal("data/two.bin", origin.Entry.FullName);
        Assert.True(tree.Holds(origin.Scope));
        Assert.Same(origin.Scope.Root, origin.FileSystem);
        Assert.Equal(4, tree.FileCount);
    }

    /// <summary>Two archive entries with the same path stay two rows; the path finds the first.</summary>
    [Fact]
    public async Task DuplicateEntriesStayTwoNodes()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("movies/shared.sfd", [1]), ("MOVIES\\SHARED.SFD", [2, 3]));
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await using var tree = await BrowseTree.LoadArchiveAsync(session.Current!, new BrowseClassifier(), token);
        var movies = Assert.Single(tree.Root.Children);
        Assert.Equal(2, movies.Children.Count);
        Assert.NotSame(movies.Children[0], movies.Children[1]);
        Assert.Same(movies.Children[0], tree.Find("movies/shared.sfd"));
        Assert.Equal(1, movies.Children[0].Size);
    }

    [Fact]
    public async Task CanceledTokenStopsListing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        var snapshot = await folder.OpenFolderAsync(token);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BrowseTree.LoadFolderAsync(snapshot, new BrowseClassifier(), canceled.Token));
    }

    /// <summary>A snapshot replaced by a newer source is not listed.</summary>
    [Fact]
    public async Task ReplacedSourceStopsListing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        var first = await folder.OpenFolderAsync(token);
        await folder.OpenFolderAsync(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BrowseTree.LoadFolderAsync(first, new BrowseClassifier(), token));
    }
}
