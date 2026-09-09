using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugSpriteFileTests
{
    [Fact]
    public void Pixels_UseArgb4444AndNativePngQuantizationAndMagentaKey()
    {
        var fixture = Create([0, 0, 0, 0, 0xFD, 0, 0, 0]);
        var file = fixture.Parse();
        Assert.Equal(new byte[] { 34, 51, 68, 17, 85, 102, 119, 255 }, file.Sprites[0].Pixels);
        Assert.Equal(new byte[] { 255, 0, 255, 0, 17, 34, 51, 255 }, file.Sprites[1].Pixels);
        Assert.Equal(0, file.Sprites[0].PackedOffset);
        Assert.Null(file.Sprites[1].PackedOffset);
    }

    [Fact]
    public void Animation_TransfersFlipsAndTracksDriftingCycleWithoutInventingDurations()
    {
        // Two program starts, four commands before program1's looping jump.
        // Command base = 14-byte sprite table + 4-byte animation table = 18.
        var fixture = Create(
        [
            0, 2, 255, 32,
            0xFB, 255, 0, 4,
            0xFE, 1, 0, 0,
            1, 3, 2, 8,
            0xFF, 30, 0, 0
        ], [0, 3]);
        var animation = fixture.Parse().TraceAnimation(0);
        Assert.Equal("cycle", animation.EndReason);
        Assert.Equal(2, animation.CycleStartFrame);
        Assert.Equal(-3, animation.CycleDeltaX);
        Assert.Equal(2, animation.CycleDeltaY);
        Assert.Equal(3, animation.Frames.Count);
        Assert.Equal(32, animation.Frames[0].EventFlags);
        Assert.Equal(((int?)0, 2, -1, false), State(animation.Frames[0]));
        Assert.Equal(((int?)1, -1, 1, true), State(animation.Frames[1]));
        Assert.Equal(((int?)1, -4, 3, true), State(animation.Frames[2]));
    }

    [Fact]
    public void TransferToCurrentAnimation_PreservesStoredProgramCounter()
    {
        var fixture = Create([0, 0, 0, 0, 0xFE, 0, 1, 0, 0xFD, 0, 0, 0]);
        var result = fixture.Parse().TraceAnimation(0);
        Assert.Equal("deleted", result.EndReason);
        Assert.Single(result.Frames);
    }

    [Fact]
    public void KeepCommand_PreservesUnknownOrCallerSuppliedSprite()
    {
        var file = Create([0xFC, 0, 0, 0, 0xFD, 0, 0, 0]).Parse();
        var unknown = Assert.Single(file.TraceAnimation(0).Frames);
        Assert.Null(unknown.SpriteIndex);
        Assert.True(unknown.KeepsPreviousSprite);
        Assert.Equal(1, Assert.Single(file.TraceAnimation(0, initialSprite: 1).Frames).SpriteIndex);
    }

    [Fact]
    public void Preview_UsesNativeMirroredOriginAndPixels()
    {
        var file = Create([0, 0, 0, 0, 0xFD, 0, 0, 0]).Parse();
        var animation = file.TraceAnimation(0, initialFlags: 4);
        var canvas = ThugSpriteRenderer.GetCanvas(file, animation);
        Assert.Equal(new ThugAnimationCanvas(-2, 0, 3, 1), canvas);
        Assert.Equal(new byte[] { 85, 102, 119, 255, 34, 51, 68, 17, 0, 0, 0, 0 },
            ThugSpriteRenderer.RenderFrame(file, Assert.Single(animation.Frames), canvas));
    }

    [Theory]
    [InlineData("anmLength")]
    [InlineData("sprLength")]
    [InlineData("palLength")]
    [InlineData("paletteIndex")]
    [InlineData("dimensions")]
    [InlineData("sheetRectangle")]
    [InlineData("jump")]
    [InlineData("transfer")]
    public void InvalidResourceBounds_AreRejected(string kind)
    {
        var fixture = Create([0, 0, 0, 0, 0xFD, 0, 0, 0]);
        switch (kind)
        {
            case "anmLength": fixture.Anm[0]++; break;
            case "sprLength": fixture.Spr[0]++; break;
            case "palLength": fixture.Pal[0]++; break;
            case "paletteIndex": fixture.Spr[2] = 128; break;
            case "dimensions": fixture.Anm[10] = 255; break;
            case "sheetRectangle": fixture.Anm[15] = 255; break;
            case "jump":
                fixture.Anm[24] = 0xFF;
                fixture.Anm[25] = 0;
                break;
            case "transfer":
                fixture.Anm[24] = 0xFE;
                fixture.Anm[25] = 127;
                break;
        }

        Assert.Throws<InvalidDataException>(fixture.Parse);
    }

    [Fact]
    public void UnknownCommands_AreReportedInsteadOfSkipped()
    {
        var fixture = Create([85, 0, 0, 0]);
        Assert.Throws<NotSupportedException>(fixture.Parse);
    }

    [Fact]
    public void NegativeJavaLength_IsNotAcceptedAsAnUnsignedBodyExtent()
    {
        var fixture = Create([0, 0, 0, 0, 0xFD, 0, 0, 0]);
        var expanded = new byte[8 + 32_768];
        fixture.Anm.CopyTo(expanded, 0);
        Write16(expanded, 0, 32_768);
        // Otherwise structurally valid: the additional four-byte records are
        // ordinary sprite-zero commands. Java would reject the array length.
        Assert.Throws<InvalidDataException>(() =>
            ThugSpriteFile.Parse(expanded, fixture.Spr, fixture.Pal, fixture.Png));
    }

    [Fact]
    public void UnsupportedControlOrdering_IsReportedInsteadOfInvented()
    {
        // h(int) handles FB only before FF, so a jump into FB is not a frame.
        var file = Create([0xFF, 20, 0, 0, 0xFB, 255, 0, 4, 0, 0, 0, 0]).Parse();
        Assert.Throws<NotSupportedException>(() => file.TraceAnimation(0));
    }

    private static (int? Sprite, int X, int Y, bool Flip) State(ThugAnimationFrame frame)
    {
        return (frame.SpriteIndex, frame.X, frame.Y, frame.FlipHorizontal);
    }

    private static Fixture Create(byte[] commands, int[]? starts = null)
    {
        starts ??= [0];
        var commandStart = 14 + starts.Length * 2;
        var anm = new byte[8 + commandStart + commands.Length];
        Write16(anm, 0, anm.Length - 8);
        Write16(anm, 4, 14);
        Write16(anm, 6, commandStart);
        new byte[] { 0, 0, 2, 1, 0, 0, 128, 0, 0, 2, 1, 0, 0, 1 }.CopyTo(anm, 8);
        for (var index = 0; index < starts.Length; index++)
        {
            Write16(anm, 22 + index * 2, commandStart + starts[index] * 4);
        }

        commands.CopyTo(anm, 8 + commandStart);
        var pal = new byte[514];
        Write16(pal, 0, 512);
        Write16(pal, 2, 0x1234);
        Write16(pal, 4, 0xF567);
        var png = ImageWriter.WritePngToMemory(2, 1, [255, 0, 255, 255, 31, 47, 63, 255]);
        return new Fixture(anm, [2, 0, 0, 1], pal, png);
    }

    private static void Write16(byte[] data, int offset, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset, 2), checked((ushort)value));
    }

    private sealed record Fixture(byte[] Anm, byte[] Spr, byte[] Pal, byte[] Png)
    {
        public ThugSpriteFile Parse()
        {
            return ThugSpriteFile.Parse(Anm, Spr, Pal, Png);
        }
    }
}