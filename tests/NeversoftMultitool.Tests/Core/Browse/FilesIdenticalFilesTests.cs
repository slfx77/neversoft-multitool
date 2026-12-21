// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     N3c fix round 3: checked files that would write one output path and hold the same bytes are one file, written
///     once, as THPS1's CD.HED lists b_hawk01.bmp, b_hawk02.bmp, b_hawk03.bmp and levsel4.bmp twice each with the same
///     bytes. Files of one path whose bytes differ all stay, so the Extract still stops on them unwritten
///     (<see cref="FilesOriginalExport.FirstShared" />).
/// </summary>
public sealed class FilesIdenticalFilesTests
{
    [Fact]
    public async Task IdenticalBankEntriesWithDifferentConversionSelectionsAreRetained()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] bank = [0x70, 0x42, 0x41, 0x56, 1, 2];
        var (wad, hed) = BrowseTestArchives.Wad(("bank.vab", bank), ("bank.vab", bank));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        Assert.Equal(2, archive.Children.Count);

        var whole = await FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, token);
        var different = await FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, token,
            static (_, _) => false);

        Assert.Single(whole);
        Assert.Equal(archive.Children, different);
    }

    /// <summary>
    ///     Entries a WAD lists twice with the same bytes are one file each: the first in tree order is kept, nothing
    ///     overlaps, and each is written once.
    /// </summary>
    [Fact]
    public async Task EntriesListedTwiceWithTheSameBytesAreWrittenOnce()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] hawk = [0x42, 0x4D, 1, 2, 3, 4];
        byte[] level = [0x42, 0x4D, 9, 9];
        var (wad, hed) = BrowseTestArchives.Wad(("b_hawk01.bmp", hawk), ("levsel4.bmp", level),
            ("b_hawk01.bmp", hawk), ("levsel4.bmp", level));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        Assert.Equal(4, archive.Children.Count);
        var files = await FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, token);
        Assert.Equal([archive.Children[0], archive.Children[2]], files);
        var copies = FilesOriginalExport.Plan(tree, files, output.Root)!;
        Assert.Null(FilesOriginalExport.FirstShared(copies.Destinations()));
        for (var index = 0; index < copies.Files.Count; index++)
        {
            await copies.CopyAsync(index, token);
        }

        Assert.Equal(hawk, await File.ReadAllBytesAsync(output.PathOf("CD.WAD/b_hawk01.bmp"), token));
        Assert.Equal(level, await File.ReadAllBytesAsync(output.PathOf("CD.WAD/levsel4.bmp"), token));
        Assert.Equal(2, Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>
    ///     With the WAD checked and Recursively extract archives on, the capture holds both copies of an entry; after
    ///     this step every route sees one.
    /// </summary>
    [Fact]
    public async Task ACheckedWadCapturedForItsEntriesKeepsOneOfEachPair()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] hawk = [0x42, 0x4D, 5, 6, 7];
        var (wad, hed) = BrowseTestArchives.Wad(("b_hawk02.bmp", hawk), ("b_hawk02.bmp", hawk), ("readme.txt", [1]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        var checks = new FilesChecks(tree.Snapshot, tree.Root);
        checks.Set(archive, true);
        checks.Sync();
        var captured = checks.CaptureFiles(true);
        Assert.Equal(3, captured.Count);
        var files = await FilesIdenticalFiles.KeepOneAsync(tree, captured, output.Root, token);
        Assert.Equal(["CD.WAD/b_hawk02.bmp", "CD.WAD/readme.txt"], files.Select(static file => file.Path));
        Assert.Same(archive.Children[0], files[0]);
    }

    /// <summary>
    ///     Entries of one path whose bytes differ all stay, at one size or at two, so the Extract stops on them before
    ///     anything is written; the list given comes back as it was.
    /// </summary>
    [Fact]
    public async Task EntriesOfOnePathWithDifferentBytesAllStay()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("same.bin", [1, 2, 3]), ("same.bin", [1, 2, 4]),
            ("short.bin", [5]), ("short.bin", [5, 6]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        var files = await FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, token);
        Assert.Same(archive.Children, files);
        var copies = FilesOriginalExport.Plan(tree, files, output.Root)!;
        Assert.Equal(output.PathOf("CD.WAD/same.bin"), FilesOriginalExport.FirstShared(copies.Destinations()));
        Assert.Empty(Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    ///     In a group of four, each later file is compared with the first: the copies of the first go, a later copy
    ///     listed after a member that differs included, the one that differs stays, and the Extract still stops on that
    ///     path.
    /// </summary>
    [Fact]
    public async Task ALaterFileIsComparedWithTheFirstOfItsPath()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("x.bin", [1, 2]), ("x.bin", [1, 2]), ("x.bin", [3, 4]),
            ("x.bin", [1, 2]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        var files = await FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, token);
        Assert.Equal([archive.Children[0], archive.Children[2]], files);
        var copies = FilesOriginalExport.Plan(tree, files, output.Root)!;
        Assert.Equal(output.PathOf("CD.WAD/x.bin"), FilesOriginalExport.FirstShared(copies.Destinations()));
    }

    /// <summary>
    ///     Three entries of one path with the same bytes are one file: the first is kept, nothing overlaps, and one
    ///     file is written.
    /// </summary>
    [Fact]
    public async Task ThreeFilesOfOnePathWithTheSameBytesAreWrittenOnce()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("x.bin", [1, 2]), ("x.bin", [1, 2]), ("x.bin", [1, 2]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        var files = await FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, token);
        Assert.Equal([archive.Children[0]], files);
        var copies = FilesOriginalExport.Plan(tree, files, output.Root)!;
        Assert.Null(FilesOriginalExport.FirstShared(copies.Destinations()));
        for (var index = 0; index < copies.Files.Count; index++)
        {
            await copies.CopyAsync(index, token);
        }

        Assert.Single(Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    ///     Names that differ only in case write one Windows path, so the same bytes under them are one file.
    /// </summary>
    [Fact]
    public async Task NamesThatDifferOnlyInCaseAreOnePath()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] title = [0x42, 0x4D, 8];
        var (wad, hed) = BrowseTestArchives.Wad(("TITLE.BMP", title), ("title.bmp", title));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        Assert.Equal(2, archive.Children.Count);
        var files = await FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, token);
        Assert.Equal([archive.Children[0]], files);
    }

    /// <summary>
    ///     Files longer than one compare buffer are read to their ends: the same bytes are one file, and a difference
    ///     in the very last byte keeps both.
    /// </summary>
    [Fact]
    public async Task LongFilesAreComparedToTheirLastByte()
    {
        var token = TestContext.Current.CancellationToken;
        var big = new byte[200_000];
        for (var index = 0; index < big.Length; index++)
        {
            big[index] = (byte)(index * 31);
        }

        var changed = (byte[])big.Clone();
        changed[^1] ^= 0xFF;
        var (wad, hed) = BrowseTestArchives.Wad(("big.bin", big), ("big.bin", big), ("late.bin", big),
            ("late.bin", changed));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        var files = await FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, token);
        Assert.Equal([archive.Children[0], archive.Children[2], archive.Children[3]], files);
    }

    /// <summary>Files of different paths are not read: the list given comes back as it was.</summary>
    [Fact]
    public async Task FilesOfDifferentPathsAreLeftAsTheyAre()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("a.bin", 9), ("CD/a.bin", 9));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        BrowseNode[] files = [tree.Find("a.bin")!, tree.Find("CD/a.bin")!];
        Assert.Same(files, await FilesIdenticalFiles.KeepOneAsync(tree, files, output.Root, token));
    }

    /// <summary>A cancelled Extract stops before it compares files of one path.</summary>
    [Fact]
    public async Task CancellationStopsTheComparison()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("same.bin", [1]), ("same.bin", [1]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FilesIdenticalFiles.KeepOneAsync(tree, archive.Children, output.Root, cancellation.Token));
    }
}
