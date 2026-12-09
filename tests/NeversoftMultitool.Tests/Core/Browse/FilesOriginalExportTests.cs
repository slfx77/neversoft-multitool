// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Texture;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     N3c: BMT's default extraction, a copy of each checked file as it is under its tree path, the file itself for a
///     loose file and the decoded entry for an archive entry, with BMT's refusals: a second file of one path, a
///     destination that is the input, and a path that leaves the output folder. Before any part writes, an Extract
///     compares the copies' destinations with the other parts' outputs
///     (<see cref="FilesOriginalExport.FirstShared" />).
/// </summary>
public sealed class FilesOriginalExportTests
{
    /// <summary>The textures of the bank in <see cref="AMemberIsWrittenAsItsContainer" />.</summary>
    private static readonly string[] BankTextures = ["tex0", "tex1"];

    /// <summary>A loose file is copied byte for byte under its path below the opened folder.</summary>
    [Fact]
    public async Task ALooseFileIsCopiedUnderItsTreePath()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("CD/title.zlb", 16), ("readme.txt", 9));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var export = FilesOriginalExport.Plan(tree, [tree.Find("CD/title.zlb")!], output.Root)!;
        await export.CopyAsync(0, token);
        Assert.Equal(await File.ReadAllBytesAsync(folder.PathOf("CD/title.zlb"), token),
            await File.ReadAllBytesAsync(output.PathOf("CD/title.zlb"), token));
        Assert.Single(Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
    }

    /// <summary>A WAD entry is written decoded under a folder named after the WAD, as BMT names them.</summary>
    [Fact]
    public async Task AWadEntryIsWrittenUnderTheArchiveAsAFolder()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] bytes = [7, 8, 9, 10];
        var (wad, hed) = BrowseTestArchives.Wad(("readme.txt", [1]), ("title_h.zlb", bytes));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await tree.EnterArchiveAsync(tree.Find("CD.WAD")!, null, token);
        var export = FilesOriginalExport.Plan(tree, [tree.Find("CD.WAD/title_h.zlb")!], output.Root)!;
        await export.CopyAsync(0, token);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(output.PathOf("CD.WAD/title_h.zlb"), token));
    }

    /// <summary>An archive opened as the source is the root, so its entries are written at the top.</summary>
    [Fact]
    public async Task AnArchiveSourceWritesItsEntriesAtTheTop()
    {
        var token = TestContext.Current.CancellationToken;
        byte[] bytes = [3, 1, 4, 1, 5];
        var (wad, hed) = BrowseTestArchives.Wad(("movies/intro.bin", bytes));
        await using var folder = BrowseTestFolder.CreateFiles(("TEST.WAD", wad), ("TEST.HED", hed));
        await using var output = BrowseTestFolder.Create();
        var snapshot = await folder.OpenArchiveAsync("TEST.WAD", token);
        await using var tree = await BrowseTree.LoadArchiveAsync(snapshot, new BrowseClassifier(), token);
        var export = FilesOriginalExport.Plan(tree, [tree.Find("movies/intro.bin")!], output.Root)!;
        await export.CopyAsync(0, token);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(output.PathOf("movies/intro.bin"), token));
    }

    /// <summary>With the opened folder as the output, a loose file would land on itself, which is refused.</summary>
    [Fact]
    public async Task TheSourceFolderAsOutputRefusesTheFileItself()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("readme.txt", 9));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var export = FilesOriginalExport.Plan(tree, [tree.Find("readme.txt")!], folder.Root)!;
        var refused = await Assert.ThrowsAsync<IOException>(() => export.CopyAsync(0, token));
        Assert.Contains("itself", refused.Message, StringComparison.Ordinal);
        Assert.Equal(9, new FileInfo(folder.PathOf("readme.txt")).Length);
    }

    /// <summary>Two checked entries of one path: the first is written, the second fails as BMT refuses it.</summary>
    [Fact]
    public async Task ASecondFileOfOnePathFailsAsAlreadyWritten()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("same.bin", [1]), ("same.bin", [2]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        Assert.Equal(2, archive.Children.Count);
        var export = FilesOriginalExport.Plan(tree, archive.Children, output.Root)!;
        await export.CopyAsync(0, token);
        var refused = await Assert.ThrowsAsync<IOException>(() => export.CopyAsync(1, token));
        Assert.Contains("already wrote", refused.Message, StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
        Assert.Equal([1], await File.ReadAllBytesAsync(output.PathOf("CD.WAD/same.bin"), token));
    }

    /// <summary>An existing file at the destination is replaced, as NMT's converters replace their outputs.</summary>
    [Fact]
    public async Task AnExistingFileIsReplaced()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("readme.txt", 9));
        await using var output = BrowseTestFolder.Create(("readme.txt", 3));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await FilesOriginalExport.Plan(tree, [tree.Find("readme.txt")!], output.Root)!.CopyAsync(0, token);
        Assert.Equal(await File.ReadAllBytesAsync(folder.PathOf("readme.txt"), token),
            await File.ReadAllBytesAsync(output.PathOf("readme.txt"), token));
    }

    /// <summary>A tree path that would leave the output folder is refused before anything is written.</summary>
    [Fact]
    public async Task APathThatLeavesTheOutputIsRefused()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("readme.txt", 9));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var escaping = new BrowseNode("escape.txt", "../escape.txt",
            new BrowseClassification(BrowseNodeKind.File, BrowseMedia.None, false), 9, tree.Root,
            new SourceEntryOrigin(new AssetReference(tree.Snapshot.Source.Id, "readme.txt"), null));
        var export = FilesOriginalExport.Plan(tree, [escaping], output.Root)!;
        await Assert.ThrowsAsync<InvalidDataException>(() => export.CopyAsync(0, token));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(output.Root)!, "escape.txt")));
        Assert.Empty(Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
    }

    /// <summary>A cancelled Extract keeps the files already written and leaves no part of the next one.</summary>
    [Fact]
    public async Task CancellationKeepsWrittenFilesAndWritesNoPartialFile()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("a.bin", 32), ("b.bin", 64));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var export = FilesOriginalExport.Plan(tree, [tree.Find("a.bin")!, tree.Find("b.bin")!], output.Root)!;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await export.CopyAsync(0, cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export.CopyAsync(1, cancellation.Token));
        Assert.Equal([output.PathOf("a.bin")], Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
    }

    /// <summary>A checked member is written as its container, whose bytes are its only bytes, once.</summary>
    [Fact]
    public async Task AMemberIsWrittenAsItsContainer()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("bank.psx", 12));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var bank = tree.Find("bank.psx")!;
        var members = BankTextures.Select(name => new BrowseNode(name, "bank.psx/" + name,
            new BrowseClassification(BrowseNodeKind.Member, BrowseMedia.Texture, false), null, bank,
            new SourceEntryOrigin(new AssetReference("test:", "bank.psx/" + name), null))).ToArray();
        bank.Kind = BrowseNodeKind.Container;
        bank.SetChildren(members);
        var checks = new FilesChecks(tree.Snapshot, tree.Root);
        checks.Set(members[1], true);
        var files = checks.CaptureFiles(false);
        Assert.Equal([bank], files);
        await FilesOriginalExport.Plan(tree, files, output.Root)!.CopyAsync(0, token);
        Assert.Equal(await File.ReadAllBytesAsync(folder.PathOf("bank.psx"), token),
            await File.ReadAllBytesAsync(output.PathOf("bank.psx"), token));
    }

    /// <summary>
    ///     A copy and a converted texture of one output path are found before anything is written: a regular title.png
    ///     is copied to the top while data/title.png converts to a flat title.png. With Create subdirectories on, the
    ///     texture lands at data/title.png and nothing overlaps.
    /// </summary>
    [Fact]
    public async Task ACopyOverAConvertedTextureIsFoundBeforeAnythingIsWritten()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("title.png", 9), ("data/title.png", 7));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var texture = tree.Find("data/title.png")!;
        var relative = FilesTextureFiles.RelativePath(texture);
        var copies = FilesOriginalExport.Plan(tree, [tree.Find("title.png")!], output.Root)!;
        Assert.Equal([output.PathOf("title.png")],
            copies.Destinations().Select(static destination => destination.Path));
        (BrowseNode, string) flat = (texture, StandardImagePaths.GetOutputPath(output.Root, relative, false));
        Assert.Equal(output.PathOf("title.png"), FilesOriginalExport.FirstShared([.. copies.Destinations(), flat]));
        (BrowseNode, string) nested = (texture, StandardImagePaths.GetOutputPath(output.Root, relative, true));
        Assert.Null(FilesOriginalExport.FirstShared([.. copies.Destinations(), nested]));
        Assert.Empty(Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    ///     Two checked entries of one path are found before anything is written, a path that differs only in case
    ///     included; one file that plans one path twice does not overlap itself.
    /// </summary>
    [Fact]
    public async Task TwoFilesOfOnePathAreFoundBeforeAnythingIsWritten()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("same.bin", [1]), ("same.bin", [2]), ("other.bin", [3]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD.WAD", wad), ("CD.HED", hed));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var archive = tree.Find("CD.WAD")!;
        await tree.EnterArchiveAsync(archive, null, token);
        var copies = FilesOriginalExport.Plan(tree, archive.Children, output.Root)!;
        var shared = output.PathOf("CD.WAD/same.bin");
        Assert.Equal(shared, FilesOriginalExport.FirstShared(copies.Destinations()));
        var (first, second) = (copies.Files[0], copies.Files[1]);
        Assert.Null(FilesOriginalExport.FirstShared([(first, shared), (first, shared)]));
        Assert.NotNull(FilesOriginalExport.FirstShared([(first, shared), (second, shared.ToUpperInvariant())]));
        Assert.Null(FilesOriginalExport.FirstShared([(first, shared), (second, output.PathOf("CD.WAD/other.bin"))]));
        Assert.Empty(Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    ///     A single-texture format's PNG and a copy of one path are found before anything is written:
    ///     data/title.img.xbx converts to a flat title.png, where a regular title.png at the top is copied. With Create
    ///     subdirectories on, the texture lands at title/title.png and nothing overlaps. A PSX names no output here: its
    ///     textures are named as it writes them
    ///     (<see cref="ACopyRefusesAFileWrittenAfterItsDestinationsWereNoted" />).
    /// </summary>
    [Fact]
    public async Task ACopyOverASingleTextureIsFoundBeforeAnythingIsWritten()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("title.png", 9), ("data/title.img.xbx", 7));
        await using var output = BrowseTestFolder.Create();
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var texture = tree.Find("data/title.img.xbx")!;
        var copies = FilesOriginalExport.Plan(tree, [tree.Find("title.png")!], output.Root)!;
        TextureExtractionRequest Request(TextureFileFormat format, bool subdirectories) =>
            new(new FileSystemAssetSource(folder.PathOf("data/title.img.xbx")), texture.Name,
                FilesTextureFiles.RelativePath(texture), format, output.Root, subdirectories, false, false);
        var flat = FilesTextureFiles.SingleTextureOutputPath(Request(TextureFileFormat.XbxImg, false))!;
        Assert.Equal(output.PathOf("title.png"), flat);
        Assert.Equal(flat, FilesOriginalExport.FirstShared([.. copies.Destinations(), (texture, flat)]));
        var nested = FilesTextureFiles.SingleTextureOutputPath(Request(TextureFileFormat.XbxImg, true))!;
        Assert.Equal(output.PathOf("title/title.png"), nested);
        Assert.Null(FilesOriginalExport.FirstShared([.. copies.Destinations(), (texture, nested)]));
        Assert.Null(FilesTextureFiles.SingleTextureOutputPath(Request(TextureFileFormat.Psx, false)));
        Assert.Empty(Directory.GetFiles(output.Root, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    ///     A destination another part wrote after the copies noted their destinations, as a PSX writes the textures it
    ///     names only then, fails as already written and keeps what that part wrote; a file that was there before is
    ///     replaced.
    /// </summary>
    [Fact]
    public async Task ACopyRefusesAFileWrittenAfterItsDestinationsWereNoted()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("a_tex.png", 9), ("readme.txt", 9));
        await using var output = BrowseTestFolder.Create(("readme.txt", 3));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var export = FilesOriginalExport.Plan(tree, [tree.Find("a_tex.png")!, tree.Find("readme.txt")!], output.Root)!;
        export.NoteDestinations();
        byte[] converted = [1, 2, 3, 4, 5];
        await File.WriteAllBytesAsync(output.PathOf("a_tex.png"), converted, token);
        var refused = await Assert.ThrowsAsync<IOException>(() => export.CopyAsync(0, token));
        Assert.Contains("already wrote", refused.Message, StringComparison.Ordinal);
        Assert.Equal(converted, await File.ReadAllBytesAsync(output.PathOf("a_tex.png"), token));
        await export.CopyAsync(1, token);
        Assert.Equal(await File.ReadAllBytesAsync(folder.PathOf("readme.txt"), token),
            await File.ReadAllBytesAsync(output.PathOf("readme.txt"), token));
    }
}
