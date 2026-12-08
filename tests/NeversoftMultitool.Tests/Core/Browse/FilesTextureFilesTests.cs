// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     What the Files view's Extract exports for a selected node, and the relative paths the texture exporters receive,
///     which must be the ones the Textures view gave the same files so the outputs land where they did.
/// </summary>
public sealed class FilesTextureFilesTests
{
    /// <summary>
    ///     A folder covers every texture file listed under it, in display order, a PSX container included; plain files,
    ///     archives not opened yet and the members of a listed container add nothing.
    /// </summary>
    [Fact]
    public void AFolderCoversTheTextureFilesListedUnderIt()
    {
        var tree = Sample.Create();
        Assert.Equal([tree.Bank, tree.Logo, tree.Psx], FilesTextureFiles.Under(tree.Root));
        Assert.Equal([tree.Bank, tree.Logo], FilesTextureFiles.Under(tree.Cd));
        Assert.Empty(FilesTextureFiles.Under(tree.Wad));
        Assert.Empty(FilesTextureFiles.Under(tree.Model));
    }

    /// <summary>A texture file covers itself, and a selected texture member stands for its container.</summary>
    [Fact]
    public void AFileCoversItselfAndAMemberItsContainer()
    {
        var tree = Sample.Create();
        Assert.Equal([tree.Logo], FilesTextureFiles.Under(tree.Logo));
        Assert.Equal([tree.Bank], FilesTextureFiles.Under(tree.Member));
        Assert.True(FilesTextureFiles.IsTextureFile(tree.Bank));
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
}
