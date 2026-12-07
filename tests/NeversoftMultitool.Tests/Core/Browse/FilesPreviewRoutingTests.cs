// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>B1: the preview surface is chosen by media before kind, so archive-named media preview as media.</summary>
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
            (BrowseNodeKind.File, BrowseMedia.Audio, FilesPreviewSurface.Media),
            (BrowseNodeKind.File, BrowseMedia.Video, FilesPreviewSurface.Media),
            (BrowseNodeKind.File, BrowseMedia.Script, FilesPreviewSurface.Contents),
            (BrowseNodeKind.File, BrowseMedia.None, FilesPreviewSurface.Contents),
            (BrowseNodeKind.Container, BrowseMedia.Texture, FilesPreviewSurface.Image),
            (BrowseNodeKind.Container, BrowseMedia.Audio, FilesPreviewSurface.Media)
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

    /// <summary>Routes a name as Files would after listing it.</summary>
    /// <param name="name">A file name.</param>
    /// <returns>The surface.</returns>
    private static FilesPreviewSurface Route(string name)
    {
        var classification = BrowseClassifierTests.WithTextureRule.Classify(name);
        return FilesPreviewRouting.Select(classification.Kind, classification.Media);
    }
}
