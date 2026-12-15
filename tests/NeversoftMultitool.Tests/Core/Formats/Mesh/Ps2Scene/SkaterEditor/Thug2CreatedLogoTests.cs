// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>How a player's graphic is fitted to clothes and boards, on small pictures made here.</summary>
public sealed class Thug2CreatedLogoTests
{
    private const int Size = 16;

    /// <summary>The graphic keeps its place and only its outermost pixels are cleared.</summary>
    [Fact]
    public void AGraphicOfFullSizeLosesOnlyItsEdge()
    {
        var logo = Thug2CreatedLogo.Fit(Corners(), Blank(Size, Size), Vector2.One, isTurned: false, board: null);

        Assert.Equal((0, 0, 0, 0), Pixel(logo, 0, 5));
        Assert.Equal((0, 0, 0, 0), Pixel(logo, Size - 1, 5));
        Assert.Equal((200, 0, 0, 255), Pixel(logo, 4, 4));
        Assert.Equal((0, 200, 0, 255), Pixel(logo, 11, 4));
        Assert.Equal((0, 0, 200, 255), Pixel(logo, 4, 11));
        Assert.Equal((200, 200, 0, 255), Pixel(logo, 11, 11));
    }

    [Fact]
    public void AGraphicOfHalfTheWidthStandsInTheMiddle()
    {
        var logo = Thug2CreatedLogo.Fit(Corners(), Blank(Size, Size), new Vector2(0.5f, 1), isTurned: false, board: null);

        Assert.Equal((0, 0, 0, 0), Pixel(logo, 2, 4));
        Assert.Equal((200, 0, 0, 255), Pixel(logo, 6, 4));
        Assert.Equal((0, 200, 0, 255), Pixel(logo, 10, 4));
        Assert.Equal((0, 0, 0, 0), Pixel(logo, 13, 4));
    }

    /// <summary>The game's own hat logos read from the top to the bottom, so a turned graphic must as well.</summary>
    [Fact]
    public void ATurnedGraphicReadsFromTheTopToTheBottom()
    {
        var logo = Thug2CreatedLogo.Fit(Corners(), Blank(Size, Size), Vector2.One, isTurned: true, board: null);

        Assert.Equal((200, 0, 0, 255), Pixel(logo, 11, 4));
        Assert.Equal((0, 200, 0, 255), Pixel(logo, 11, 11));
        Assert.Equal((0, 0, 200, 255), Pixel(logo, 4, 4));
        Assert.Equal((200, 200, 0, 255), Pixel(logo, 4, 11));
    }

    [Fact]
    public void ABoardShowsAroundTheGraphicOnIt()
    {
        var wood = Filled(Size, Size, (90, 60, 30, 255));

        var board = Thug2CreatedLogo.Fit(Corners(), Blank(Size, Size), new Vector2(1, 0.5f), isTurned: false, wood);

        Assert.Equal((90, 60, 30, 255), Pixel(board, 4, 1));
        Assert.Equal((200, 0, 0, 255), Pixel(board, 4, 6));
        Assert.Equal((90, 60, 30, 255), Pixel(board, 4, 14));
        Assert.Equal((90, 60, 30, 255), Pixel(wood, 4, 6));
    }

    [Fact]
    public void ABoardOfAnotherSizeIsRefused() => Assert.Throws<InvalidDataException>(() =>
        Thug2CreatedLogo.Fit(Corners(), Blank(Size, Size), Vector2.One, isTurned: false, Blank(Size, Size * 2)));

    // Red, green, blue and yellow quarters, at twice the size of the result.
    private static Ps2Texture Corners()
    {
        const int side = Size * 2;
        var picture = Blank(side, side);
        for (var i = 0; i < side * side; i++)
        {
            var (right, low) = (i % side >= Size, i / side >= Size);
            (byte, byte, byte) colour = (right, low) switch
            {
                (false, false) => (200, 0, 0),
                (true, false) => (0, 200, 0),
                (false, true) => (0, 0, 200),
                _ => (200, 200, 0)
            };
            (picture.Pixels![i * 4], picture.Pixels[i * 4 + 1], picture.Pixels[i * 4 + 2]) = colour;
            picture.Pixels[i * 4 + 3] = 255;
        }

        return picture;
    }

    private static Ps2Texture Blank(int width, int height) => new(0, width, height, 0, 0, new byte[width * height * 4]);

    private static Ps2Texture Filled(int width, int height, (byte, byte, byte, byte) colour)
    {
        var picture = Blank(width, height);
        for (var i = 0; i < width * height * 4; i += 4)
        {
            (picture.Pixels![i], picture.Pixels[i + 1], picture.Pixels[i + 2], picture.Pixels[i + 3]) = colour;
        }

        return picture;
    }

    private static (int, int, int, int) Pixel(Ps2Texture picture, int x, int y)
    {
        var at = (y * picture.Width + x) * 4;
        return (picture.Pixels![at], picture.Pixels[at + 1], picture.Pixels[at + 2], picture.Pixels[at + 3]);
    }
}
