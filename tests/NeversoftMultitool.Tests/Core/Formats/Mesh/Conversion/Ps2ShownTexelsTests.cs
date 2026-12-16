// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2ShownTexelsTests
{
    private const ulong ClampBoth = 5;

    [Theory]
    [InlineData(0f, 0f, 0.5f, 1f, 0ul, "OPAQUE")] // the solid left half, up to the line where both halves meet
    [InlineData(0f, 0f, 0.5625f, 1f, 0ul, "MASK")] // a little of the faint half, like the rim of a wheel
    [InlineData(0f, 0f, 1f, 1f, 0ul, "BLEND")]
    [InlineData(0.5f, 0f, 1f, 1f, 0ul, "BLEND")] // the faint half, like a soft shadow
    [InlineData(1f, 0f, 1.5f, 1f, 0ul, "OPAQUE")] // the picture goes on with its solid half
    [InlineData(1f, 0f, 1.5f, 1f, ClampBoth, "BLEND")] // the picture goes on with its last column
    [InlineData(-0.75f, 0.2f, -0.75f, 0.2f, 0ul, "OPAQUE")] // one point: a surface of one color
    [InlineData(0.75f, 0.2f, 0.75f, 0.2f, 0ul, "BLEND")]
    [InlineData(0f, 0f, 40f, 40f, 0ul, "BLEND")] // many repeats
    public void Classify_LooksOnlyAtWhatTheSurfaceShows(float left, float top, float right, float bottom, ulong clamp, string mode)
    {
        Ps2Vertex[] corners = [At(left, top), At(right, top), At(left, bottom), At(right, bottom)];

        Assert.Equal(mode, Ps2ShownTexels.Classify(new Ps2GeomLeaf { Vertices = corners, DmaClamp1 = clamp }, Halves()));
    }

    [Fact]
    public void Classify_FollowsASlantedEdge()
    {
        // The lower left triangle of the square misses the hole in the upper right corner of the picture.
        var png = Png(8, 8, 0, static (x, y) => x >= 6 && y < 2);
        Ps2Vertex[] lowerLeft = [At(0f, 0f), At(0f, 1f), At(1f, 1f)];
        Ps2Vertex[] upperRight = [At(0f, 0f), At(1f, 0f), At(1f, 1f)];

        Assert.Equal("OPAQUE", Ps2ShownTexels.Classify(new Ps2GeomLeaf { Vertices = lowerLeft }, png));
        Assert.Equal("MASK", Ps2ShownTexels.Classify(new Ps2GeomLeaf { Vertices = upperRight }, png));
    }

    [Fact]
    public void Classify_BlendsWhatItsCornersFade()
    {
        Ps2Vertex[] corners = [At(0f, 0f), At(0.5f, 0f), At(0f, 1f, 100)];

        Assert.Equal("BLEND", Ps2ShownTexels.Classify(new Ps2GeomLeaf { Vertices = corners }, Halves()));
        Assert.Equal("BLEND", Ps2ShownTexels.Classify(new Ps2GeomLeaf { Vertices = [] }, Halves()));
    }

    private static byte[] Halves() => Png(16, 8, 90, static (x, _) => x >= 8);

    private static byte[] Png(int width, int height, byte alpha, Func<int, int, bool> isFaint)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            pixels[i * 4 + 3] = isFaint(i % width, i / width) ? alpha : (byte)255;
        }

        return PngExporter.Encode(new DecodedImage(width, height, pixels));
    }

    // The console counts V from below.
    private static Ps2Vertex At(float u, float fromAbove, byte alpha = 128) =>
        new(new Vector3(u, 0f, fromAbove), Vector3.Zero, 128, 128, 128, alpha, u, 1f - fromAbove, false, true, true, false);
}
