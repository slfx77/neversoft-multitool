// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     B1: the preview surface is chosen by media before kind, so archive-named media preview as media. B2: a node
///     whose surface is missing falls through to the next surface its media has, so a PSX shows its first texture
///     until the 3D view exists.
/// </summary>
public sealed class FilesPreviewRoutingTests
{
    [Fact]
    public void SelectsByMediaBeforeKind()
    {
        (BrowseNodeKind Kind, BrowseMedia Media, FilesPreviewSurface Expected)[] cases =
        [
            (BrowseNodeKind.Folder, BrowseMedia.None, FilesPreviewSurface.Placeholder),
            (BrowseNodeKind.Folder, BrowseMedia.Texture, FilesPreviewSurface.Placeholder),
            (BrowseNodeKind.Archive, BrowseMedia.None, FilesPreviewSurface.Placeholder),
            (BrowseNodeKind.Container, BrowseMedia.None, FilesPreviewSurface.Placeholder),
            (BrowseNodeKind.File, BrowseMedia.Model | BrowseMedia.Texture, FilesPreviewSurface.Model),
            (BrowseNodeKind.File, BrowseMedia.Level, FilesPreviewSurface.Model),
            (BrowseNodeKind.File, BrowseMedia.Texture, FilesPreviewSurface.Image),
            (BrowseNodeKind.File, BrowseMedia.Bitmap, FilesPreviewSurface.Image),
            (BrowseNodeKind.File, BrowseMedia.Audio, FilesPreviewSurface.Audio),
            (BrowseNodeKind.File, BrowseMedia.Texture | BrowseMedia.Audio, FilesPreviewSurface.Image),
            (BrowseNodeKind.File, BrowseMedia.Video, FilesPreviewSurface.Media),
            (BrowseNodeKind.File, BrowseMedia.Script, FilesPreviewSurface.Contents),
            (BrowseNodeKind.File, BrowseMedia.None, FilesPreviewSurface.Contents),
            (BrowseNodeKind.Container, BrowseMedia.Texture, FilesPreviewSurface.Image),
            (BrowseNodeKind.Container, BrowseMedia.Audio, FilesPreviewSurface.Audio)
        ];
        Assert.Equal(cases.Select(static row => row.Expected),
            cases.Select(static row => FilesPreviewRouting.Select(row.Kind, row.Media)));
    }

    /// <summary>
    ///     Real names: a worldzone PAK previews as a level, and a PS2 IMG, a PC .dat image and a GBA cart as pictures,
    ///     although all four are archive names; only an archive name no media rule claims gets the placeholder.
    /// </summary>
    [Fact]
    public void ArchiveNamedMediaPreviewAsMedia()
    {
        (string Name, FilesPreviewSurface Expected)[] cases =
        [
            ("z_ho.pak.ps2", FilesPreviewSurface.Model), ("skater.img.ps2", FilesPreviewSurface.Image),
            ("blackimg.dat", FilesPreviewSurface.Image), ("THPS2.gba", FilesPreviewSurface.Image),
            ("bits.psx", FilesPreviewSurface.Model), ("legal.rle", FilesPreviewSurface.Image),
            ("CD.WAD", FilesPreviewSurface.Placeholder), ("game.qb", FilesPreviewSurface.Contents),
            ("readme.txt", FilesPreviewSurface.Contents)
        ];
        Assert.Equal(cases.Select(static row => row.Expected), cases.Select(static row => Route(row.Name)));
    }

    /// <summary>
    ///     With only the picture surface registered (step 5), a PSX, a model and texture file, shows its texture; a
    ///     container of pictures shows its picture; a model alone, audio and a level without a surface show Contents;
    ///     a container whose media has no surface shows the placeholder.
    /// </summary>
    [Fact]
    public void FallsThroughToTheNextAvailableSurface()
    {
        (BrowseNodeKind Kind, BrowseMedia Media, FilesPreviewSurface Expected)[] cases =
        [
            (BrowseNodeKind.File, BrowseMedia.Model | BrowseMedia.Texture, FilesPreviewSurface.Image),
            (BrowseNodeKind.Container, BrowseMedia.Model | BrowseMedia.Texture, FilesPreviewSurface.Image),
            (BrowseNodeKind.Member, BrowseMedia.Texture, FilesPreviewSurface.Image),
            (BrowseNodeKind.File, BrowseMedia.Bitmap, FilesPreviewSurface.Image),
            (BrowseNodeKind.File, BrowseMedia.Model, FilesPreviewSurface.Contents),
            (BrowseNodeKind.File, BrowseMedia.Level, FilesPreviewSurface.Contents),
            (BrowseNodeKind.File, BrowseMedia.Audio, FilesPreviewSurface.Contents),
            (BrowseNodeKind.Container, BrowseMedia.Audio, FilesPreviewSurface.Placeholder),
            (BrowseNodeKind.Folder, BrowseMedia.Texture, FilesPreviewSurface.Placeholder)
        ];
        Assert.Equal(cases.Select(static row => row.Expected),
            cases.Select(static row => FilesPreviewRouting.Select(row.Kind, row.Media, ImageOnly)));
        Assert.Equal(FilesPreviewSurface.Model, FilesPreviewRouting.Select(BrowseNodeKind.File,
            BrowseMedia.Model | BrowseMedia.Texture, static _ => true));
        Assert.Equal(FilesPreviewSurface.Contents, FilesPreviewRouting.Select(BrowseNodeKind.File,
            BrowseMedia.Model | BrowseMedia.Texture, static _ => false));
    }

    /// <summary>Contents is offered beside a media surface for files with bytes of their own, never for folders.</summary>
    [Fact]
    public async Task ContentsIsOfferedForFilesOnly()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(BrowseClassifierTests.WithTextureRule, token);
        Assert.True(FilesPreviewRouting.HasContents(tree.Find("Rle/legal.rle")!));
        Assert.True(FilesPreviewRouting.HasContents(tree.Find("Psx/Ps1/bits.psx")!));
        Assert.True(FilesPreviewRouting.HasContents(tree.Find("Archives/CD.WAD")!));
        Assert.False(FilesPreviewRouting.HasContents(tree.Find("Rle")!));
        Assert.False(FilesPreviewRouting.HasContents(tree.Root));
    }

    /// <summary>Whether a surface exists when only the picture surface is registered.</summary>
    /// <param name="surface">A media surface.</param>
    /// <returns>True for Image.</returns>
    private static bool ImageOnly(FilesPreviewSurface surface) => surface == FilesPreviewSurface.Image;

    /// <summary>Routes a name as Files would after listing it.</summary>
    /// <param name="name">A file name.</param>
    /// <returns>The surface.</returns>
    private static FilesPreviewSurface Route(string name)
    {
        var classification = BrowseClassifierTests.WithTextureRule.Classify(name);
        return FilesPreviewRouting.Select(classification.Kind, classification.Media);
    }
}
