// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

public sealed class DirectMapAssetReferenceTests
{
    [Fact]
    public async Task DirectLevelAndAssetsShareOneReferenceUntilTheSourceIsReopened()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = BrowseTestFolder.Create(("Original/skhan.psx", 5), ("Other/skhan.psx", 5),
            ("Original/items.psx", 5));
        var path = fixture.PathOf("Original/skhan.psx");
        var first = await fixture.OpenArchiveAsync("Original/skhan.psx", token);
        await using var oldTree = await BrowseTree.LoadArchiveAsync(first, new BrowseClassifier(), token);
        var oldRow = Assert.Single(oldTree.Root.Children);
        Assert.Null(oldTree.LevelReference(oldRow));
        oldRow.LevelName = "The Hangar";
        var fromMaps = BrowseSourceFiles.ReferenceForPath(first, first, path);
        Assert.NotNull(fromMaps);
        Assert.Equal("skhan.psx", fromMaps.Path);
        Assert.Equal(fromMaps, oldTree.LevelReference(oldRow));
        Assert.Null(BrowseSourceFiles.ReferenceForPath(first, first, fixture.PathOf("Other/skhan.psx")));
        Assert.Null(BrowseSourceFiles.ReferenceForPath(first, first, fixture.PathOf("Original/items.psx")));

        var current = await fixture.OpenArchiveAsync("Original/skhan.psx", token);
        Assert.True(first.CancellationToken.IsCancellationRequested);
        Assert.Null(oldTree.LevelReference(oldRow));
        Assert.Null(BrowseSourceFiles.ReferenceForPath(first, first, path));
        Assert.Null(BrowseSourceFiles.ReferenceForPath(current, first, path));

        await using var tree = await BrowseTree.LoadArchiveAsync(current, new BrowseClassifier(), token);
        var newRow = Assert.Single(tree.Root.Children);
        newRow.LevelName = "The Hangar";
        Assert.Null(tree.LevelReference(oldRow));
        Assert.Equal(BrowseSourceFiles.ReferenceForPath(current, current, path), tree.LevelReference(newRow));
    }

    [Fact]
    public async Task FolderReferenceDoesNotEscapeAndAnActualArchiveIsNotItsOwnEntry()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("skhan.psx", [3, 4]));
        await using var fixture = BrowseTestFolder.CreateFiles(("CD/skhan.psx", [1, 2]),
            ("CD.WAD", wad), ("CD.HED", hed));
        await using var unrelated = BrowseTestFolder.Create(("CD/skhan.psx", 2));
        var folder = await fixture.OpenFolderAsync(token);
        Assert.Equal("CD/skhan.psx", BrowseSourceFiles.ReferenceForPath(folder, folder, fixture.PathOf("CD/skhan.psx"))?.Path);
        Assert.Null(BrowseSourceFiles.ReferenceForPath(folder, folder, unrelated.PathOf("CD/skhan.psx")));

        var archive = await fixture.OpenArchiveAsync("CD.WAD", token);
        Assert.Null(BrowseSourceFiles.ReferenceForPath(archive, archive, fixture.PathOf("CD.WAD")));
        await using var tree = await BrowseTree.LoadArchiveAsync(archive, new BrowseClassifier(), token);
        var row = Assert.Single(tree.Root.Children);
        row.LevelName = "The Hangar";
        Assert.IsType<ArchiveEntryOrigin>(row.Origin);
        Assert.Null(tree.LevelReference(row));
    }
}
