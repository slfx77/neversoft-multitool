// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Rendering;

/// <summary>Checks the coverage recovered from pictures of one scene over black and over white.</summary>
public sealed class DisplayMatteTests
{
    /// <summary>A pixel both pictures agree on is solid; one that follows the backdrop is empty.</summary>
    [Fact]
    public void SolidAndEmptyPixelsAreExact()
    {
        byte[] onBlack = [10, 200, 30, 255, 0, 0, 0, 255];
        byte[] onWhite = [10, 200, 30, 255, 255, 255, 255, 255];
        Assert.Equal(new byte[] { 10, 200, 30, 255, 0, 0, 0, 0 }, DisplayMatte.Combine(onBlack, onWhite));
    }

    /// <summary>The PS1 average, B/2+F/2, is half coverage of the front colour.</summary>
    [Fact]
    public void AverageBlendKeepsItsFrontColourAtHalfCoverage()
    {
        // Front (120, 80, 40): over black it shows half of itself, over white that plus half of white.
        byte[] onBlack = [60, 40, 20, 255];
        byte[] onWhite = [188, 168, 148, 255];
        Assert.Equal(new byte[] { 120, 80, 40, 127 }, DisplayMatte.Combine(onBlack, onWhite));
    }

    /// <summary>An additive glow keeps the colour the PS1 shows over black.</summary>
    [Fact]
    public void AdditiveGlowKeepsItsColourOverBlack()
    {
        byte[] onBlack = [200, 100, 0, 255];
        byte[] onWhite = [255, 255, 255, 255];
        var pixel = DisplayMatte.Combine(onBlack, onWhite);
        Assert.Equal(new byte[] { 255, 128, 0, 200 }, pixel);
        // Composited over black the tile shows the glow again, within rounding.
        Assert.Equal(200, pixel[0] * pixel[3] / 255);
        Assert.InRange(pixel[1] * pixel[3] / 255, 99, 101);
    }

    /// <summary>A subtractive surface over nothing becomes a dark veil.</summary>
    [Fact]
    public void SubtractiveSurfaceDarkensTheBackdrop()
    {
        byte[] onBlack = [0, 0, 0, 255];
        byte[] onWhite = [155, 205, 255, 255];
        Assert.Equal(new byte[] { 0, 0, 0, 100 }, DisplayMatte.Combine(onBlack, onWhite));
    }

    /// <summary>Two pictures of different sizes are refused.</summary>
    [Fact]
    public void PicturesMustMatch()
    {
        Assert.Throws<ArgumentException>(() => DisplayMatte.Combine(new byte[4], new byte[8]));
    }
}
