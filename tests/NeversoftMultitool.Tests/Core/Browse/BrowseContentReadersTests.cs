// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     The Contents surface's readers: the exact listed entry under its own source lease, or an entered archive's entry
///     under its scope's lease, and nothing else.
/// </summary>
public sealed class BrowseContentReadersTests
{
    [Fact]
    public async Task LooseFileReaderReadsItsBytes()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await using var reader = await BrowseContentReaders.CreateAsync(tree.Find("Rle/legal.rle")!, tree);
        Assert.NotNull(reader);
        Assert.Equal(8, reader.Length);
        var page = await reader.ReadAsync(0, 64, token);
        Assert.Equal(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 }, page.Bytes.ToArray());
    }

    /// <summary>B6: the one entry of a plain file opened as the source reads as that file.</summary>
    [Fact]
    public async Task PlainFileSourceEntryReadsTheFile()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("fixture.rom", 2));
        var snapshot = await folder.OpenArchiveAsync("fixture.rom", token);
        await using var tree = await BrowseTree.LoadArchiveAsync(snapshot, new BrowseClassifier(), token);
        await using var reader = await BrowseContentReaders.CreateAsync(Assert.Single(tree.Root.Children), tree);
        Assert.NotNull(reader);
        var page = await reader.ReadAsync(0, 64, token);
        Assert.Equal(new byte[] { 0, 1 }, page.Bytes.ToArray());
    }

    /// <summary>Folders and the source root have no bytes of their own.</summary>
    [Fact]
    public async Task LevelsHaveNoReader()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        Assert.Null(await BrowseContentReaders.CreateAsync(tree.Root, tree));
        Assert.Null(await BrowseContentReaders.CreateAsync(tree.Find("Psx")!, tree));
    }

    /// <summary>An entry of another source is never read through this tree's lease.</summary>
    [Fact]
    public async Task EntryOfAnotherSourceHasNoReader()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var stranger = new BrowseNode("other.bin", "other.bin",
            new BrowseClassification(BrowseNodeKind.File, BrowseMedia.None, false), 1, tree.Root,
            new SourceEntryOrigin(new AssetReference("test:other", "other.bin"), null));
        Assert.Null(await BrowseContentReaders.CreateAsync(stranger, tree));
    }

    /// <summary>An entry of an archive another tree entered is never read through this tree.</summary>
    [Fact]
    public async Task ArchiveEntryOfAnotherTreeHasNoReader()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("top.txt", [1]));
        await using var folder = BrowseTestFolder.CreateFiles(("TEST.WAD", wad), ("TEST.HED", hed));
        var snapshot = await folder.OpenFolderAsync(token);
        await using var first = await BrowseTree.LoadFolderAsync(snapshot, new BrowseClassifier(), token);
        await using var second = await BrowseTree.LoadFolderAsync(snapshot, new BrowseClassifier(), token);
        await first.EnterArchiveAsync(first.Find("TEST.WAD")!, null, token);
        var entry = first.Find("TEST.WAD/top.txt")!;
        Assert.Null(await BrowseContentReaders.CreateAsync(entry, second));
        await using var own = await BrowseContentReaders.CreateAsync(entry, first);
        Assert.NotNull(own);
    }

    /// <summary>A tree whose source was replaced gives no new reader.</summary>
    [Fact]
    public async Task ReplacedSourceGivesNoReader()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await folder.OpenFolderAsync(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BrowseContentReaders.CreateAsync(tree.Find("readme.txt")!, tree));
    }
}
