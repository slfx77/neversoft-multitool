// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Tables;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     B12: a Files level is searched, filtered and sorted over its nodes, off the UI thread and without tiles, so a
///     recursive listing of tens of thousands of rows reaches the table as one array.
/// </summary>
public sealed class FilesLevelRowsTests
{
    /// <summary>Headers and toolbar commands both sort the lazy listing, including the separate folder sort.</summary>
    /// <param name="key">The shared table or menu column.</param>
    /// <param name="column">The corresponding Files listing column.</param>
    [Theory]
    [InlineData("name", (int)FilesSortColumn.Name)]
    [InlineData("details", (int)FilesSortColumn.Type)]
    [InlineData("size", (int)FilesSortColumn.Size)]
    [InlineData("folder", (int)FilesSortColumn.Folder)]
    public void SharedSortKeepsTheListingColumnAndDirection(string key, int column)
    {
        Assert.Equal(default, FilesSort.FromTable(TableSort.None));
        var first = TableSort.None.Toggle(key);
        Assert.Equal(new FilesSort((FilesSortColumn)column, false), FilesSort.FromTable(first));
        Assert.Equal(new FilesSort((FilesSortColumn)column, true), FilesSort.FromTable(first.Toggle(key)));
    }

    /// <summary>Without search, filter or sort the rows keep the file listing's order.</summary>
    [Fact]
    public async Task NoSortKeepsTheListingOrder()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(BrowseClassifierTests.WithTextureRule, token);
        var rows = FilesLevelRows.Create(tree.Root, includeSubfolders: true, token);
        Assert.Equal(rows.Listing.Nodes, rows.Order(string.Empty, null, default, Types(rows), token));
        Assert.Equal(rows.Listing.Nodes.Count, rows.Count);
    }

    /// <summary>Search matches the name or the path without case, as Shared's filter matched the tile's fields.</summary>
    [Fact]
    public async Task SearchMatchesNameOrPathWithoutCase()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(BrowseClassifierTests.WithTextureRule, token);
        var rows = FilesLevelRows.Create(tree.Root, includeSubfolders: true, token);
        Assert.Equal(["bits.psx", "items2.psx", "items10.psx"],
            rows.Order("pS1", null, default, Types(rows), token).Select(static node => node.Name));
        Assert.Equal(["legal.rle"], rows.Order("LEGAL", null, default, Types(rows), token).Select(static n => n.Name));
        Assert.Empty(rows.Order("missing", null, default, Types(rows), token));
    }

    /// <summary>The type filter shows a row when one of its types is shown; null shows every type.</summary>
    [Fact]
    public async Task TypeFilterShowsRowsOfShownTypes()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(BrowseClassifierTests.WithTextureRule, token);
        var rows = FilesLevelRows.Create(tree.Root, includeSubfolders: true, token);
        var legal = tree.Find("Rle/legal.rle")!;
        var shown = BrowseTypeIds.Of(legal).ToHashSet(StringComparer.Ordinal);
        var expected = rows.Listing.Nodes.Where(node => BrowseTypeIds.Of(node).Any(shown.Contains)).ToArray();
        var order = rows.Order(string.Empty, shown, default, Types(rows), token);
        Assert.Contains(legal, order);
        Assert.Equal(expected, order);
        Assert.Empty(rows.Order(string.Empty, new HashSet<string>(StringComparer.Ordinal), default, Types(rows),
            token));
    }

    /// <summary>Models reuses the same source rows, including mixed model/texture files, with independent filters.</summary>
    [Fact]
    public async Task ModelsScopeKeepsFilesChoicesAndFolderVisibility()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(BrowseClassifierTests.WithTextureRule, token);
        var rows = FilesLevelRows.Create(tree.Root, includeSubfolders: true, token);
        var choices = new BrowseTypeChoices();
        choices.ReplaceOptions([.. rows.Listing.Options.Where(static option => option.Id != BrowseTypeIds.Folder)]);
        string[] Names(bool folders) => rows.Order(string.Empty, choices.ShownTypes(folders), default, Types(rows), token)
            .Select(static node => node.Name).ToArray();

        choices.Selection.SetSelected(BrowseTypeIds.Model, false);
        choices.Selection.SetSelected(BrowseTypeIds.Texture, false);
        Assert.Equal(["readme.txt", "CD.WAD", "legal.rle"], Names(false));
        choices.SelectModels(true);
        Assert.Equal(["bits.psx", "items2.psx", "items10.psx"], Names(false));
        Assert.Equal(["Archives", "Psx", "Rle", "bits.psx", "items2.psx", "items10.psx"], Names(true));
        choices.Selection.SelectAll(false);
        Assert.Equal(["Archives", "Psx", "Rle"], Names(true));
        choices.SelectModels(false);
        Assert.Equal(["readme.txt", "CD.WAD", "legal.rle"], Names(false));
        choices.SelectModels(true);
        Assert.Empty(Names(false));
    }

    /// <summary>Every column sorts both ways; rows that compare equal keep their listing order in both directions.</summary>
    /// <param name="sortedColumn">The sorted column, as its FilesSortColumn value (the enum is internal to the app).</param>
    /// <param name="descending">Whether the order is reversed.</param>
    [Theory]
    [InlineData((int)FilesSortColumn.Name, false)]
    [InlineData((int)FilesSortColumn.Name, true)]
    [InlineData((int)FilesSortColumn.Type, false)]
    [InlineData((int)FilesSortColumn.Type, true)]
    [InlineData((int)FilesSortColumn.Size, false)]
    [InlineData((int)FilesSortColumn.Size, true)]
    [InlineData((int)FilesSortColumn.Folder, false)]
    [InlineData((int)FilesSortColumn.Folder, true)]
    public async Task SortsEveryColumnStably(int sortedColumn, bool descending)
    {
        var column = (FilesSortColumn)sortedColumn;
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(BrowseClassifierTests.WithTextureRule, token);
        var rows = FilesLevelRows.Create(tree.Root, includeSubfolders: true, token);
        var types = Types(rows);
        var order = rows.Order(string.Empty, null, new FilesSort(column, descending), types, token);
        Assert.Equal(rows.Count, order.Length);
        Assert.Equal(rows.Listing.Nodes.ToHashSet(), order.ToHashSet());
        var listed = rows.Listing.Nodes.Select(static (node, index) => (node, index))
            .ToDictionary(static pair => pair.node, static pair => pair.index);
        var text = NaturalStringComparer.OrdinalIgnoreCase;
        for (var index = 1; index < order.Length; index++)
        {
            var (left, right) = (order[index - 1], order[index]);
            var compared = column switch
            {
                FilesSortColumn.Name => text.Compare(left.Name, right.Name),
                FilesSortColumn.Type => text.Compare(types[(left.Kind, left.Media)], types[(right.Kind, right.Media)]),
                FilesSortColumn.Size => (left.Size ?? -1).CompareTo(right.Size ?? -1),
                _ => text.Compare(rows.FolderOf(left), rows.FolderOf(right))
            };
            if (compared == 0)
            {
                Assert.True(listed[left] < listed[right], $"{left.Path} and {right.Path} lost their listing order.");
            }
            else
            {
                Assert.True(descending ? compared > 0 : compared < 0, $"{left.Path} is out of order before {right.Path}.");
            }
        }
    }

    /// <summary>The Folder text of a row is its folder below the level, the same text the listing computed.</summary>
    [Fact]
    public async Task FolderOfMatchesTheListing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var rows = FilesLevelRows.Create(tree.Root, includeSubfolders: true, token);
        for (var index = 0; index < rows.Count; index++)
        {
            Assert.Equal(rows.Listing.Folders[index], rows.FolderOf(rows.Listing.Nodes[index]));
        }

        Assert.Equal(string.Empty, rows.FolderOf(tree.Root));
        Assert.Equal(rows.Listing.Nodes.Select(static node => (node.Kind, node.Media)).Distinct().Order(),
            rows.TypeKeys.Order());
    }

    /// <summary>A canceled order throws, so a newer search or a closing source stops a long one.</summary>
    [Fact]
    public async Task CanceledOrderThrows()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var rows = FilesLevelRows.Create(tree.Root, includeSubfolders: true, token);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        Assert.Throws<OperationCanceledException>(() =>
            rows.Order(string.Empty, null, new FilesSort(FilesSortColumn.Name, false), Types(rows), canceled.Token));
        Assert.Throws<OperationCanceledException>(() => FilesLevelRows.Create(tree.Root, true, canceled.Token));
    }

    /// <summary>
    ///     A recursive level of thousands of files in nested folders lists every file once and sorts by Size with the
    ///     largest first, on the test's worker thread: nothing here needs the UI thread.
    /// </summary>
    [Fact]
    public async Task LargeRecursiveLevelOrdersOffTheUiThread()
    {
        var token = TestContext.Current.CancellationToken;
        var files = Enumerable.Range(0, 1500)
            .Select(static index => ($"Set{index % 15}/Sub{index % 4}/file{index}.bin", 1 + index % 97)).ToArray();
        await using var folder = BrowseTestFolder.Create(files);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var rows = await Task.Run(() => FilesLevelRows.Create(tree.Root, includeSubfolders: true, token), token);
        var order = await Task.Run(() => rows.Order("file1", null, new FilesSort(FilesSortColumn.Size, true),
            Types(rows), token), token);
        var expected = files.Where(static file => Path.GetFileName(file.Item1).Contains("file1", StringComparison.Ordinal))
            .Select(static file => file.Item2).OrderDescending();
        Assert.Equal(expected, order.Select(static node => (int)node.Size!.Value));
        Assert.All(order, static node => Assert.False(node.IsFolder));
    }

    /// <summary>The Type texts a sort compares: the invariant name of each kind and media, enough for ordering.</summary>
    /// <param name="rows">The level's rows.</param>
    /// <returns>One text per kind and media among the rows.</returns>
    private static Dictionary<(BrowseNodeKind Kind, BrowseMedia Media), string> Types(FilesLevelRows rows) =>
        rows.TypeKeys.ToDictionary(static key => key, static key => $"{key.Media} {key.Kind}");
}
