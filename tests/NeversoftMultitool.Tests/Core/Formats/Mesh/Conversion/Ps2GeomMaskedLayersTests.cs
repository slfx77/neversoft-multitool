// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Grass that grows through dirt is drawn as dirt, a mask and grass on one shape. The grass takes the mask.</summary>
public sealed class Ps2GeomMaskedLayersTests
{
    private const uint Dirt = 0x11111111, Mask = 0x22222222, Grass = 0x33333333;

    [Theory]
    [InlineData(new[] { 0, 1, 2 })]
    [InlineData(new[] { 2, 1, 0 })] // a level lists them in any order, and their pass says which comes first
    public void TheGrassTakesTheMaskWhereItLies(int[] order)
    {
        Ps2GeomLeaf[] ground = [Leaf(Dirt, 0x0A, 0), Leaf(Mask, 0x44, 1, 64), Leaf(Grass, 0x54, 2, tiles: 8)];

        var (material, picture, mesh) = Convert([.. order.Select(i => ground[i])], Array.IndexOf(order, 2));

        using (picture)
        {
            Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
            // The mask is there on the left only, and fades by half at its corners. The grass is still eight tiles wide.
            Assert.Equal((12, 12), (picture.Width, picture.Height));
            Assert.Equal((new Rgba32(0, 200, 0, 128), 0), (picture[0, 6], picture[11, 6].A));
            Assert.All(mesh.Primitives[0].Vertices, vertex => Assert.Equal((1f, true), (vertex.Color.W, vertex.TexCoord is { X: 0 or 1, Y: 0 or 1 })));
        }
    }

    [Fact]
    public void AMaskThatCoversALandscapeFadesThePatchAtItsCorners()
    {
        // A quarter of a texel, next to the middle between the two.
        var (_, picture, mesh) = Convert([Leaf(Dirt, 0x0A, 0), Leaf(Mask, 0x44, 1, tiles: 0.125f, from: 0.5f), Leaf(Grass, 0x54, 2, tiles: 8)], 2);

        using (picture)
        {
            Assert.Equal((2, 1, 255), (picture.Width, picture.Height, picture[0, 0].A));
            Assert.All(mesh.Primitives[0].Vertices, vertex => Assert.Equal(vertex.Position.X == 0f ? 0.5f : 0.25f, vertex.Color.W, 2));
        }
    }

    [Fact]
    public void AMaskIsNeverLostToALargePicture()
    {
        var (_, picture, _) = Convert([Leaf(Dirt, 0x0A, 0), Leaf(Mask, 0x44, 1, 64), Leaf(Grass, 0x54, 2, tiles: 5000)], 2);

        using (picture)
        {
            Assert.Equal((1024, 1024), (picture.Width, picture.Height));
            Assert.Equal((128, 0), (picture[0, 500].A, picture[1023, 500].A));
        }
    }

    [Fact]
    public void LayersAreDrawnInTheOrderOfTheirPasses()
    {
        var document = new ModelDocument { Name = "ground", SourceKind = ModelSourceKind.Ps2Geom };

        Ps2SceneGeometryWriter.PopulatePs2Geom(document,
            new Ps2GeomScene { Leaves = [Leaf(Grass, 0x54, 2), Leaf(Mask, 0x44, 1), Leaf(Dirt, 0x0A, 0)] }, null, null);

        Assert.Equal(["leaf_00002", "leaf_00001", "leaf_00000"], document.Nodes.Select(node => document.Meshes[node.MeshIndex!.Value].Name));
        Assert.All(document.Meshes, mesh => Assert.Equal(mesh.Name, $"leaf_{mesh.Primitives[0].MaterialIndex:D5}"));
    }

    [Fact]
    public void TheMaskAndTheGrassStayTheRightWayUp()
    {
        Rgba32 green = new(0, 200, 0, 255), blue = new(0, 0, 200, 255);
        var (_, picture, mesh) = Convert([Leaf(Mask, 0x44, 1), Leaf(Grass, 0x54, 2)], 1,
            mask: Picture(new Rgba32(0, 0, 0, 255), new Rgba32(0, 0, 0, 0), upright: true), grass: Picture(green, blue, upright: true));

        using (picture)
        {
            Assert.Equal((255, 200), (picture[0, 0].A, picture[0, 0].G));
            Assert.Equal((0, 200), (picture[0, picture.Height - 1].A, picture[0, picture.Height - 1].B));
            // The console counts V from below, and these corners lie as high as their V says.
            Assert.All(mesh.Primitives[0].Vertices, vertex => Assert.Equal(1f - vertex.Position.Y, vertex.TexCoord.Y));
        }
    }

    [Fact]
    public void AMaskThatListsItsTrianglesInAnotherOrderLiesOnTheSamePlace()
    {
        Ps2GeomLeaf mask = Leaf(Mask, 0x44, 1), grass = Leaf(Grass, 0x54, 2);
        var (_, expected, _) = Convert([mask, grass], 1);
        var (_, picture, mesh) = Convert([mask.WithGeometry([.. Enumerable.Reverse(mask.Vertices).Select(static (vertex, i) => vertex with { IsStripRestart = i < 2 })], [0]), grass], 1);

        using (expected)
        using (picture)
        {
            Assert.Equal((expected.Width, expected.Height), (picture.Width, picture.Height));
            for (var x = 0; x < picture.Width; x++)
            {
                Assert.Equal(expected[x, 0], picture[x, 0]);
            }

            Assert.Equal(2, mesh.Primitives.Sum(static part => part.TriangleCount));
        }
    }

    [Fact]
    public void WhereTheMaskFailsItsTestTheDirtsAlphaIsKept()
    {
        const ulong atLeastOneOrKeep = 0x5001B;
        var (_, picture, _) = Convert([Leaf(Dirt, 0x0A, 0), Leaf(Mask, 0x44, 1, 64, test: atLeastOneOrKeep), Leaf(Grass, 0x54, 2, tiles: 8)], 2);

        using (picture)
        {
            Assert.Equal((128, 255), (picture[0, 6].A, picture[11, 6].A));
        }
    }

    [Theory]
    [InlineData(1f)] // another shape
    [InlineData(null)] // nothing but the grass
    public void WithoutAMaskTheGrassIsDrawnAsItIs(float? shift)
    {
        List<Ps2GeomLeaf> leaves = shift is { } x ? [Leaf(Mask, 0x44, 1, shift: x), Leaf(Grass, 0x54, 2)] : [Leaf(Grass, 0x54, 2)];

        var (_, picture, _) = Convert(leaves, leaves.Count - 1);

        using (picture)
        {
            Assert.Equal((2, 1, 255, 255), (picture.Width, picture.Height, picture[0, 0].A, picture[1, 0].A));
        }
    }

    private static (RenderMaterial Material, Image<Rgba32> Picture, ModelMesh Mesh) Convert(List<Ps2GeomLeaf> leaves, int at, byte[]? mask = null,
        byte[]? grass = null)
    {
        var document = new ModelDocument { Name = "ground", SourceKind = ModelSourceKind.Ps2Geom };
        Ps2SceneGeometryWriter.PopulatePs2Geom(document, new Ps2GeomScene { Leaves = leaves }, checksum => checksum switch
        {
            Dirt => Picture(new Rgba32(90, 60, 30, 255), new Rgba32(90, 60, 30, 255)),
            Mask => mask ?? Picture(new Rgba32(0, 0, 0, 255), new Rgba32(0, 0, 0, 0)),
            Grass => grass ?? Picture(new Rgba32(0, 200, 0, 255), new Rgba32(0, 200, 0, 255)),
            _ => null
        }, null);
        var mesh = document.Meshes.Single(mesh => mesh.Name == $"leaf_{at:D5}");
        var material = document.Materials[mesh.Primitives[0].MaterialIndex];
        return (material, Image.Load<Rgba32>(document.Textures[material.TextureIndex!.Value].PngBytes), mesh);
    }

    private static Ps2GeomLeaf Leaf(uint texture, byte alpha, uint pass, byte opacity = 128, float tiles = 1f, float from = 0f, float shift = 0f, ulong test = 0)
    {
        (float X, float Y)[] corners = [(0f, 0f), (1f, 0f), (0f, 1f), (1f, 1f)];
        return new Ps2GeomLeaf
        {
            Checksum = texture,
            TextureChecksum = texture,
            DmaAlpha1 = alpha,
            DmaTest1 = test,
            DmaClamp1 = texture == Mask ? 5u : 0u,
            Flags = pass << 6,
            Vertices =
            [
                .. corners.Select(corner => new Ps2Vertex(new Vector3(corner.X + shift, corner.Y, 0f), Vector3.UnitZ, 128, 128, 128, opacity,
                    from + corner.X * tiles, from + corner.Y * tiles, true, true, true, false))
            ]
        };
    }

    private static byte[] Picture(Rgba32 first, Rgba32 second, bool upright = false)
    {
        using var image = upright ? new Image<Rgba32>(1, 2) { [0, 0] = first, [0, 1] = second } : new Image<Rgba32>(2, 1) { [0, 0] = first, [1, 0] = second };
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }
}
