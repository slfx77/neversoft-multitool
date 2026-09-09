using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugLevelFileTests
{
    [Fact]
    public void ModuleMap_PreservesRowOrderTileReferencesAndNativeColorConversion()
    {
        var fixture = Create();
        var file = fixture.Parse();
        var level = Assert.Single(file.Levels);
        var pixels = ThugLevelRenderer.RenderTileLayer(level);
        Assert.Equal((64, 16), (level.PixelWidth, level.PixelHeight));
        Assert.Equal(new byte[] { 17, 34, 51, 255 }, Pixel(pixels, 64, 0, 0));
        Assert.Equal(new byte[] { 255, 0, 255, 0 }, Pixel(pixels, 64, 32, 0));
        Assert.Equal(new byte[] { 17, 34, 51, 255 }, Pixel(pixels, 64, 40, 0));
        Assert.Equal(new byte[] { 17, 34, 51, 255 }, Pixel(pixels, 64, 32, 8));
        Assert.Equal(new byte[] { 255, 0, 255, 0 }, Pixel(pixels, 64, 40, 8));
    }

    [Fact]
    public void ObjectRecords_PreserveSignedFieldsConstructorOffsetsAndAnimationBindings()
    {
        var fixture = Create();
        fixture.Types[2 + 3 * 8 + 1] = 251; // -5
        fixture.Types[2 + 3 * 8 + 7] = 249; // -7
        fixture.Objects = BuildObjects(
            Object(0, 0, 10, -20, 2), Object(3, 4, -12, -10, 4),
            Object(27, 16, 100, -20, -6), Object(33, 0, 10, 0, 0));
        var file = fixture.Parse();
        var level = Assert.Single(file.Levels);
        Assert.Equal([0, 1, 37, 1], level.Objects.Select(item => item.AnimationIndex));
        Assert.Equal(new byte[] { 128, 4, 16, 2 }, level.Objects.Select(item => item.SpawnFlags));
        Assert.Equal((-17, -16, -2), (level.Objects[1].AdjustedY, level.Objects[1].ScreenX, level.Objects[1].ScreenY));
        Assert.Equal((-128, -1, 127),
            (level.Objects[1].ParameterA, level.Objects[1].ParameterB, level.Objects[1].ParameterC));
        var poses = ThugLevelRenderer.ResolveObjects(file, level);
        Assert.Equal([0, 3, 0, 33], poses.Select(pose => pose.SpriteIndex));
        Assert.True(poses[0].Visible);
        Assert.False(poses[3].Visible);
        Assert.Equal((level.Objects[1].ScreenX, level.Objects[1].ScreenY), (poses[1].ScreenX, poses[1].ScreenY));
    }

    [Fact]
    public void Backdrop_UsesArithmeticQuarterScrollHorizontalWrapAndDistinctFillConversion()
    {
        var fixture = Create();
        var level = Assert.Single(fixture.Parse().Levels);
        var pixels = ThugLevelRenderer.RenderBackdrop(level, new ThugSceneView(-4, 116, 3, 4));
        Assert.Equal(new byte[] { 31, 47, 63, 255 }, Pixel(pixels, 3, 0, 0)); // top fill
        Assert.Equal(new byte[] { 68, 85, 102, 255 }, Pixel(pixels, 3, 0, 1)); // wrapped column1
        Assert.Equal(new byte[] { 17, 34, 51, 255 }, Pixel(pixels, 3, 1, 1));
        Assert.Equal(new byte[] { 175, 191, 207, 255 }, Pixel(pixels, 3, 0, 3)); // bottom fill
        var packLevel = Assert.Single(fixture.Parse(true).Levels);
        Assert.Null(packLevel.Backdrop);
        Assert.All(ThugLevelRenderer.RenderBackdrop(packLevel, new ThugSceneView(0, 0, 3, 4)),
            value => Assert.Equal(0, value));
    }

    [Fact]
    public void ObjectPreview_PreservesMirroredOriginClipsViewportAndKeepsHiddenRecords()
    {
        var fixture = Create();
        // Sprite3 has two pixels, originX=1, originY=1. Mirroring changes
        // both the image order and the anchor-to-left-edge displacement.
        fixture.Objects = BuildObjects(Object(3, 4, 3, -13, 0), Object(33, 0, 3, -13, 0));
        var file = fixture.Parse();
        var level = Assert.Single(file.Levels);
        var scene = ThugLevelRenderer.Render(file, level, new ThugSceneView(2, 2, 2, 1));
        Assert.Equal(2, scene.Poses.Count);
        Assert.Equal(new byte[] { 0, 255, 0, 255, 255, 0, 0, 255 }, scene.Objects);
        Assert.Equal(scene.Objects, scene.Composite);
    }

    [Fact]
    public void DrawOrder_UsesDepthThenXAndTypeSpecificPlayerOcclusionThreshold()
    {
        var fixture = Create();
        fixture.Types[2 + 4 * 8 + 7] = 5;
        fixture.Objects = BuildObjects(Object(0, 0, 20, 0, 4), Object(4, 0, 40, 0, 8),
            Object(7, 0, 30, 0, 8), Object(7, 0, 10, 0, 8));
        var file = fixture.Parse();
        var level = Assert.Single(file.Levels);
        // Regular order [3,2,1]. Type4 subtracts five from depth8, so
        // player depth4 inserts after it despite the ordinary depth sort.
        Assert.Equal([3, 2, 1, 0], ThugLevelRenderer.GetDrawOrder(file, level,
            ThugLevelRenderer.ResolveObjects(file, level)).Select(pose => pose.ObjectIndex));
    }

    [Fact]
    public void AnimationCycle_DisplacementContinuesAfterTheRecordedCycle()
    {
        var fixture = Create(true);
        fixture.Objects = BuildObjects(Object(0, 0, 10, -16, 0));
        var file = fixture.Parse();
        var pose = Assert.Single(ThugLevelRenderer.ResolveObjects(file, file.Levels[0], 3));
        Assert.Equal(18, pose.X); // Four updates of +2, starting at10.
        Assert.Equal(18, pose.ScreenX);
    }

    [Theory]
    [InlineData("mapTruncated")]
    [InlineData("mapModule")]
    [InlineData("mapMarker")]
    [InlineData("objectTruncated")]
    [InlineData("objectTrailing")]
    [InlineData("objectType")]
    [InlineData("nativeCapacity")]
    [InlineData("typesLength")]
    public void InvalidResourceRelationships_AreRejected(string kind)
    {
        var fixture = Create();
        switch (kind)
        {
            case "mapTruncated": fixture.Maps = fixture.Maps[..^1]; break;
            case "mapModule": fixture.Maps[4] = 2; break;
            case "mapMarker": fixture.Maps[0] = 2; break;
            case "objectTruncated": fixture.Objects = [1]; break;
            case "objectTrailing": fixture.Objects = [0, 0]; break;
            case "objectType": fixture.Objects = BuildObjects(Object(36, 0, 0, 0, 0)); break;
            case "nativeCapacity": fixture.Objects = [103, .. new byte[103 * 11]]; break;
            case "typesLength": fixture.Types[0]--; break;
        }

        Assert.Throws<InvalidDataException>(() => fixture.Parse());
    }

    [Fact]
    public void Modules_RejectTruncationAndMissingSheetTile()
    {
        var fixture = Create();
        Assert.Throws<InvalidDataException>(() => ThugLevelFile.ParseTileSet("test", [1, 4, 2, 8], fixture.Png));
        Assert.Throws<InvalidDataException>(() =>
            ThugLevelFile.ParseTileSet("test", [1, 4, 2, 8, 2, 0, 0, 0, 0, 0, 0, 0], fixture.Png));
    }

    private static byte[] Pixel(byte[] pixels, int width, int x, int y)
    {
        return pixels.AsSpan((y * width + x) * 4, 4).ToArray();
    }

    private static Fixture Create(bool moving = false)
    {
        const int count = 36;
        const int commandStart = count * 7 + 42 * 2;
        var anm = new byte[8 + commandStart + 8];
        Write16(anm, 0, anm.Length - 8);
        Write16(anm, 4, count * 7);
        Write16(anm, 6, commandStart);
        for (var index = 0; index < count; index++)
        {
            new byte[] { 0, 0, 2, 1, 1, 1, 128 }.CopyTo(anm, 8 + index * 7);
        }

        for (var index = 0; index < 42; index++)
        {
            Write16(anm, 8 + count * 7 + index * 2, commandStart);
        }

        new byte[]
        {
            moving ? (byte)0 : (byte)0xFC, moving ? (byte)2 : (byte)0, 0, 0, 0xFF, commandStart & 255,
            commandStart >> 8, 0
        }.CopyTo(anm, 8 + commandStart);
        var spr = new byte[2 + count * 2];
        Write16(spr, 0, count * 2);
        for (var index = 0; index < count; index++)
        {
            spr[3 + index * 2] = 1;
        }

        var pal = new byte[514];
        Write16(pal, 0, 512);
        Write16(pal, 2, 0xFF00);
        Write16(pal, 4, 0xF0F0);
        var pngPixels = new byte[16 * 8 * 4];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                (x < 8 ? new byte[] { 31, 47, 63, 255 } : [255, 0, 255, 255]).CopyTo(pngPixels, (y * 16 + x) * 4);
            }
        }

        var png = ImageWriter.WritePngToMemory(16, 8, pngPixels);
        var sprites = ThugSpriteFile.Parse(anm, spr, pal, png);
        var set = ThugLevelFile.ParseTileSet("test",
            [2, 4, 2, 8, 0, 0, 0, 0, 0, 0, 0, 0, 4, 2, 8, 1, 0, 1, 0, 0, 1, 0, 1], png);
        var types = new byte[290];
        Write16(types, 0, 288);
        var backdrop = new ThugImage("bg", 2, 2,
            [17, 34, 51, 255, 68, 85, 102, 255, 119, 136, 153, 255, 170, 187, 204, 255]);
        return new Fixture(sprites, set, backdrop, types, png);
    }

    private static byte[] Object(byte type, byte flags, short x, short y, short depth)
    {
        var record = new byte[] { type, flags, 0, 0, 0, 0, 0, 0, 128, 255, 127 };
        Write16(record, 2, unchecked((ushort)x));
        Write16(record, 4, unchecked((ushort)y));
        Write16(record, 6, unchecked((ushort)depth));
        return record;
    }

    private static byte[] BuildObjects(params byte[][] records)
    {
        return [(byte)records.Length, .. records.SelectMany(record => record)];
    }

    private static void Write16(byte[] data, int offset, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset, 2), checked((ushort)value));
    }

    private sealed class Fixture(ThugSpriteFile sprites, ThugTileSet set, ThugImage backdrop, byte[] types, byte[] png)
    {
        public byte[] Maps { get; set; } = [1, 2, 1, 8, 0, 1];
        public byte[] Objects { get; set; } = [0];
        public byte[] Types { get; } = types;
        public byte[] Png { get; } = png;

        public ThugLevelFile Parse(bool levelPack = false)
        {
            return ThugLevelFile.Parse(Maps, Objects, Types, sprites, [set, set], [backdrop, backdrop], levelPack);
        }
    }
}