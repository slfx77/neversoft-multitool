// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Tests.Core.Formats.Nds;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     Which nodes the Files view's Extract reads as texture files, and the relative paths the texture exporters receive,
///     which must be the ones the Textures view gave the same files so the outputs land where they did; and which
///     archives Recursively extract archives opens. Which checked files an Extract reads is
///     <see cref="FilesChecksTests" />.
/// </summary>
public sealed class FilesTextureFilesTests
{
    /// <summary>
    ///     A texture file has bytes of its own: a listed PSX container and a PNG are texture files; a texture member, a
    ///     model and a folder are not.
    /// </summary>
    [Fact]
    public void TextureFilesAreFilesWithTextureMedia()
    {
        var tree = Sample.Create();
        Assert.True(FilesTextureFiles.IsTextureFile(tree.Bank));
        Assert.True(FilesTextureFiles.IsTextureFile(tree.Logo));
        Assert.False(FilesTextureFiles.IsTextureFile(tree.Member));
        Assert.False(FilesTextureFiles.IsTextureFile(tree.Model));
        Assert.False(FilesTextureFiles.IsTextureFile(tree.Cd));
    }

    /// <summary>
    ///     A loose file keeps its path below the opened folder with the system's separator, as the Textures view's
    ///     Path.GetRelativePath gave it; an archive entry is "archive::entry" after the outermost archive's folder.
    /// </summary>
    [Fact]
    public void RelativePathsAreTheTexturesViewPaths()
    {
        var tree = Sample.Create();
        Assert.Equal(Path.Combine("CD", "items.psx"), FilesTextureFiles.RelativePath(tree.Bank));
        Assert.Equal(Path.Combine("CD", "logo.png"), FilesTextureFiles.RelativePath(tree.Logo));
        Assert.Equal("skater.psx", FilesTextureFiles.RelativePath(tree.Psx));
        Assert.Equal(Path.Combine("CD", "game.nds::data/a.btx"),
            FilesTextureFiles.ArchiveEntryPath("CD", "game.nds", "data/a.btx"));
        Assert.Equal("game.nds::data/a.btx", FilesTextureFiles.ArchiveEntryPath(string.Empty, "game.nds", "data/a.btx"));
        Assert.Equal("CD.WAD::pre/ap.pre::a.png",
            FilesTextureFiles.ArchiveEntryPath(null, "CD.WAD::pre/ap.pre", "a.png"));
    }

    /// <summary>
    ///     Before an Extract, a DS cart in the opened folder is opened, as the Textures view's folder scan opened it;
    ///     another archive in the folder, such as a WAD, stays closed, and so do files.
    /// </summary>
    [Fact]
    public void ADsCartInTheFolderOpensForTexturesAndAWadDoesNot()
    {
        var tree = Sample.Create();
        var cart = new BrowseNode("game.nds", "CD/game.nds",
            new BrowseClassification(BrowseNodeKind.Archive, BrowseMedia.None, true), 4, tree.Cd,
            Sample.Of("CD/game.nds"));
        Assert.True(FilesTextureFiles.OpensForTextures(cart));
        Assert.False(FilesTextureFiles.OpensForTextures(tree.Wad));
        Assert.False(FilesTextureFiles.OpensForTextures(tree.Logo));
        Assert.False(FilesTextureFiles.OpensForTextures(tree.Cd));
    }

    /// <summary>
    ///     Recursively extract archives opens an archive that is not a texture file: a WAD, a DS cart, a .pre in an
    ///     opened archive. A GBA cart (texture media) stays a texture file, and a container, a file and a folder are
    ///     not archives.
    /// </summary>
    [Fact]
    public void ArchivesOpenForTheirContentsButTextureFilesDoNot()
    {
        var tree = Sample.Create();
        var cart = new BrowseNode("game.nds", "CD/game.nds",
            new BrowseClassification(BrowseNodeKind.Archive, BrowseMedia.None, true), 4, tree.Cd,
            Sample.Of("CD/game.nds"));
        var gba = new BrowseNode("game.gba", "CD/game.gba",
            new BrowseClassification(BrowseNodeKind.Archive, BrowseMedia.Texture, true), 4, tree.Cd,
            Sample.Of("CD/game.gba"));
        Assert.True(FilesTextureFiles.OpensForContents(tree.Wad));
        Assert.True(FilesTextureFiles.OpensForContents(cart));
        Assert.False(FilesTextureFiles.OpensForContents(gba));
        Assert.False(FilesTextureFiles.OpensForContents(tree.Bank));
        Assert.False(FilesTextureFiles.OpensForContents(tree.Logo));
        Assert.False(FilesTextureFiles.OpensForContents(tree.Cd));
    }

    /// <summary>
    ///     Opening for Recursively extract archives opens the WAD in a folder and the .pre nested in it, and a DS
    ///     cart; a WAD without its table is recorded as failed and stays a file; a cancelled listing stops at once.
    /// </summary>
    [Fact]
    public async Task ListArchivesOpensFolderArchivesNestedArchivesAndCarts()
    {
        var token = TestContext.Current.CancellationToken;
        var pre = FilesBitmapFilesTests.Pre(("images/a.tga", [1, 2, 3]));
        var (wad, hed) = BrowseTestArchives.Wad(("pre/ap.pre", pre), ("readme.txt", [1]));
        await using var folder = BrowseTestFolder.CreateFiles(("CD/CD.WAD", wad), ("CD/CD.HED", hed),
            ("Carts/game.nds", NdsStreamingInputTests.BuildRom("a.bik", "b.bik")), ("Broken/LOST.WAD", [1, 2, 3, 4]));
        await using var tree = await folder.LoadFolderTreeAsync(token);
        using (var cancelled = new CancellationTokenSource())
        {
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                FilesTextureFiles.ListArchivesAsync(tree, tree.Root, null, cancelled.Token));
        }

        List<string> opened = [];
        await FilesTextureFiles.ListArchivesAsync(tree, tree.Root, new SynchronousProgress(opened.Add), token);
        Assert.Equal(BrowseChildState.Loaded, tree.Find("CD/CD.WAD")!.ChildState);
        Assert.Equal(BrowseChildState.Loaded, tree.Find("CD/CD.WAD/pre/ap.pre")!.ChildState);
        Assert.NotNull(tree.Find("CD/CD.WAD/pre/ap.pre/images/a.tga"));
        Assert.Equal(BrowseChildState.Loaded, tree.Find("Carts/game.nds")!.ChildState);
        var lost = tree.Find("Broken/LOST.WAD")!;
        Assert.Equal(BrowseChildState.Failed, lost.ChildState);
        Assert.Equal(BrowseNodeKind.File, lost.Kind);
        Assert.Contains("CD.WAD", opened);
        Assert.Contains("ap.pre", opened);
        Assert.Contains("game.nds", opened);
    }

    /// <summary>A folder source with a CD folder, a texture bank listed as a container, a WAD, a model and textures.</summary>
    private sealed record Sample(BrowseNode Root, BrowseNode Cd, BrowseNode Bank, BrowseNode Member, BrowseNode Logo,
        BrowseNode Wad, BrowseNode Model, BrowseNode Psx)
    {
        internal static Sample Create()
        {
            var root = new BrowseNode("Root", string.Empty, BrowseClassification.Folder, null, null,
                new SourceRootOrigin("test:"));
            var cd = new BrowseNode("CD", "CD", BrowseClassification.Folder, null, root, FolderOrigin.Instance);
            var bank = Leaf(cd, "items.psx", BrowseMedia.Texture);
            var member = new BrowseNode("tex0", "CD/items.psx/tex0",
                new BrowseClassification(BrowseNodeKind.Member, BrowseMedia.Texture, false), null, bank,
                Of("CD/items.psx/tex0"));
            bank.Kind = BrowseNodeKind.Container;
            bank.SetChildren([member]);
            var logo = Leaf(cd, "logo.png", BrowseMedia.Texture);
            var wad = new BrowseNode("SKATE.WAD", "CD/SKATE.WAD",
                new BrowseClassification(BrowseNodeKind.Archive, BrowseMedia.None, true), 4, cd, Of("CD/SKATE.WAD"));
            var model = Leaf(cd, "board.ddm", BrowseMedia.Model);
            cd.SetChildren([wad, model, logo, bank]);
            var psx = Leaf(root, "skater.psx", BrowseMedia.Texture | BrowseMedia.Model);
            root.SetChildren([psx, cd]);
            return new Sample(root, cd, bank, member, logo, wad, model, psx);
        }

        private static BrowseNode Leaf(BrowseNode parent, string name, BrowseMedia media)
        {
            var path = parent.Path.Length == 0 ? name : parent.Path + "/" + name;
            return new BrowseNode(name, path, new BrowseClassification(BrowseNodeKind.File, media, false), 1, parent,
                Of(path));
        }

        internal static SourceEntryOrigin Of(string path) => new(new AssetReference("test:", path), null);
    }

    /// <summary>Reports at once on the caller's thread, so a test sees every report when the listing returns.</summary>
    /// <param name="report">Receives each report.</param>
    private sealed class SynchronousProgress(Action<string> report) : IProgress<string>
    {
        /// <inheritdoc />
        public void Report(string value) => report(value);
    }
}
