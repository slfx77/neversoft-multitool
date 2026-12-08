// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>C4: a tile goes to the first lane whose media its node has, so models (step 7) come before pictures.</summary>
public sealed class FilesThumbnailLanesTests
{
    private static readonly BrowseMedia[] ModelsThenPictures = [FilesThumbnailLanes.Models, FilesThumbnailLanes.Pictures];
    private static readonly BrowseMedia[] PicturesOnly = [FilesThumbnailLanes.Pictures];

    [Fact]
    public void FirstLaneWithTheNodesMediaDrawsIt()
    {
        (BrowseNodeKind Kind, BrowseMedia Media, int Both, int PicturesAlone)[] cases =
        [
            (BrowseNodeKind.File, BrowseMedia.Model | BrowseMedia.Texture, 0, 0),
            (BrowseNodeKind.Container, BrowseMedia.Model | BrowseMedia.Texture, 0, 0),
            (BrowseNodeKind.File, BrowseMedia.Model, 0, -1),
            (BrowseNodeKind.File, BrowseMedia.Level, 0, -1),
            (BrowseNodeKind.File, BrowseMedia.Texture, 1, 0),
            (BrowseNodeKind.Member, BrowseMedia.Texture, 1, 0),
            (BrowseNodeKind.File, BrowseMedia.Bitmap, 1, 0),
            (BrowseNodeKind.File, BrowseMedia.Audio, -1, -1),
            (BrowseNodeKind.File, BrowseMedia.None, -1, -1),
            (BrowseNodeKind.Archive, BrowseMedia.None, -1, -1),
            (BrowseNodeKind.Folder, BrowseMedia.Texture, -1, -1)
        ];
        Assert.Equal(cases.Select(static row => row.Both),
            cases.Select(static row => FilesThumbnailLanes.Select(row.Kind, row.Media, ModelsThenPictures)));
        Assert.Equal(cases.Select(static row => row.PicturesAlone),
            cases.Select(static row => FilesThumbnailLanes.Select(row.Kind, row.Media, PicturesOnly)));
        Assert.Equal(-1, FilesThumbnailLanes.Select(BrowseNodeKind.File, BrowseMedia.Texture, []));
    }

    /// <summary>Real names: a PSX gets the model lane, a PS2 IMG and an RLE the picture lane, a WAD none.</summary>
    [Fact]
    public void RealNamesGoToTheirLanes()
    {
        (string Name, int Lane)[] cases =
        [
            ("bits.psx", 0), ("z_ho.pak.ps2", 0), ("level.bsp", 0), ("skater.img.ps2", 1), ("legal.rle", 1),
            ("CD.WAD", -1), ("readme.txt", -1)
        ];
        Assert.Equal(cases.Select(static row => row.Lane), cases.Select(static row =>
        {
            var classification = BrowseClassifierTests.WithTextureRule.Classify(row.Name);
            return FilesThumbnailLanes.Select(classification.Kind, classification.Media, ModelsThenPictures);
        }));
    }

    /// <summary>
    ///     A lane that declines a node passes it on: a PSX the model scanner declines (only textures) goes to the
    ///     picture lane, while a model or level file has no further lane and keeps its glyph.
    /// </summary>
    [Fact]
    public void DeclinedNodeGoesToTheNextLaneWithItsMedia()
    {
        Assert.Equal(1, FilesThumbnailLanes.Next(BrowseNodeKind.File, BrowseMedia.Model | BrowseMedia.Texture,
            ModelsThenPictures, 0));
        Assert.Equal(-1, FilesThumbnailLanes.Next(BrowseNodeKind.File, BrowseMedia.Model, ModelsThenPictures, 0));
        Assert.Equal(-1, FilesThumbnailLanes.Next(BrowseNodeKind.File, BrowseMedia.Level, ModelsThenPictures, 0));
        Assert.Equal(-1, FilesThumbnailLanes.Next(BrowseNodeKind.File, BrowseMedia.Texture, ModelsThenPictures, 1));
        Assert.Equal(-1, FilesThumbnailLanes.Next(BrowseNodeKind.Folder, BrowseMedia.Texture, ModelsThenPictures, -1));
        Assert.Equal(0, FilesThumbnailLanes.Next(BrowseNodeKind.File, BrowseMedia.Model | BrowseMedia.Texture,
            ModelsThenPictures, -1));
        var psx = BrowseClassifierTests.WithTextureRule.Classify("bits.psx");
        Assert.Equal(1, FilesThumbnailLanes.Next(psx.Kind, psx.Media, ModelsThenPictures, 0));
    }

    /// <summary>Texture media wins over bitmap media, so a name both claim looks as it does in Textures.</summary>
    [Fact]
    public void TextureReadersComeBeforeTheBitmapDecoder()
    {
        Assert.True(FilesThumbnailLanes.IsTexture(BrowseMedia.Texture | BrowseMedia.Bitmap));
        Assert.True(FilesThumbnailLanes.IsTexture(BrowseMedia.Texture | BrowseMedia.Model));
        Assert.False(FilesThumbnailLanes.IsTexture(BrowseMedia.Bitmap));
    }
}
