// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>The further passes of the Xbox and Windows materials, each a surface of its own where one picture cannot show them.</summary>
public sealed class XbxPassLayersTests
{
    private const uint Wall = 0x11111111, Poster = 0x22222222, Mask = 0x33333333;
    private const uint Blend = 5, FixedBlend = 6, ThroughMask = 12, AroundMask = 13;

    private static readonly Vector2[] Square = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];
    private static readonly Vector2[] Upper = [new(0, 0), new(1, 0), new(0, 0.5f), new(1, 0.5f)];
    private static readonly Rgba32 Red = new(200, 0, 0, 255), Green = new(0, 100, 0, 255);

    [Fact]
    public void APassWithPlacesOfItsOwnIsASurface()
    {
        var document = Convert([new XbxPass { TextureChecksum = Wall }, new XbxPass { TextureChecksum = Poster, BlendMode = Blend, VAddressing = XbxPass.Clamp }],
            1, Upper);

        Assert.Collection(Assert.Single(document.Meshes).Primitives,
            wall => AssertLook(document, wall, ModelAlphaMode.Opaque, Red, Square),
            poster => AssertLook(document, poster, ModelAlphaMode.Blend, Green, Upper));
        Assert.Equal(ModelTextureWrap.ClampToEdge, document.Textures[1].WrapV);
    }

    [Fact]
    public void PassesThatLieOnEachOtherAreOnePicture()
    {
        var document = Convert([new XbxPass { TextureChecksum = Wall }, new XbxPass { TextureChecksum = Poster, BlendMode = Blend }], 1, Square);

        AssertLook(document, Assert.Single(Assert.Single(document.Meshes).Primitives), ModelAlphaMode.Opaque, Green, Square);
    }

    [Theory]
    [InlineData(Blend, 0, XbxMaterialFlags.PassIgnoreVertexAlpha, 1)] // Nothing of this pass fades.
    [InlineData(FixedBlend, 128, 0, 1)]
    [InlineData(Blend, 0, 0, 2)]
    public void CornersFadeEachPassByItself(uint mode, uint fixedAlpha, uint flags, int surfaces)
    {
        var document = Convert([
            new XbxPass { TextureChecksum = Wall },
            new XbxPass { TextureChecksum = Poster, BlendMode = mode, FixedAlpha = fixedAlpha, Flags = flags }
        ], 0.25f, Square);

        var primitives = Assert.Single(document.Meshes).Primitives;
        Assert.Equal(surfaces, primitives.Count);
        Assert.All(primitives, static surface => Assert.All(surface.Vertices, static corner => Assert.Equal(0.25f, corner.Color.W)));
    }

    /// <summary>A solid picture lets through what is behind it where the corners fade it.</summary>
    [Theory]
    [InlineData(0, 1, 0.25f, ModelAlphaMode.Opaque)]
    [InlineData(Blend, 1, 1, ModelAlphaMode.Opaque)]
    [InlineData(Blend, 1, 0.25f, ModelAlphaMode.Blend)]
    public void CornersFadeASolidPicture(uint mode, int passes, float alpha, ModelAlphaMode expected)
    {
        var document = Convert([.. Enumerable.Repeat(new XbxPass { TextureChecksum = Wall, BlendMode = mode }, passes)], alpha);

        Assert.Equal(expected, Assert.Single(document.Materials).AlphaMode);
    }

    /// <summary>The game drops the flag, and the corners of the PS2 level have the product.</summary>
    [Theory]
    [InlineData(false, 0.25f, 0.5f)]
    [InlineData(true, 0.25f, 0.5f)]
    [InlineData(false, 0.5f, 1)]
    [InlineData(false, 0, 1)] // A reader that does not know the colour leaves it black.
    public void ThePassColoursItsCorners(bool hasColor, float color, float expected)
    {
        var document = Convert([new XbxPass { TextureChecksum = Wall, HasColor = hasColor, Color = new Vector3(color) }], 1);

        Assert.All(Assert.Single(Assert.Single(document.Meshes).Primitives).Vertices,
            corner => Assert.Equal(new Vector4(expected, expected, expected, 1), corner.Color));
    }

    [Fact]
    public void AFixedBlendHasTheSameAlphaEverywhere()
    {
        var document = Convert([new XbxPass { TextureChecksum = Mask, BlendMode = FixedBlend, FixedAlpha = 32 }], 0.5f);

        var look = Assert.Single(document.Materials);
        Assert.Equal((ModelAlphaMode.Blend, 0.25f), (look.AlphaMode, look.BaseColor.W));
        Assert.All(Assert.Single(Assert.Single(document.Meshes).Primitives).Vertices, static corner => Assert.Equal(1, corner.Color.W));
        Assert.All(Pixels(document, look), static pixel => Assert.Equal(255, pixel.A));
    }

    /// <summary>The pass before it is clear but for its lower right quarter, and its corners let half of that through.</summary>
    [Theory]
    [InlineData(ThroughMask, 0, 128)]
    [InlineData(AroundMask, 255, 127)]
    public void APassShowsThroughOrAroundTheAlphaOfTheOneBefore(uint mode, int clear, int solid)
    {
        var document = Convert([
            new XbxPass { TextureChecksum = Wall }, new XbxPass { TextureChecksum = Mask, BlendMode = Blend, UAddressing = XbxPass.Clamp, VAddressing = XbxPass.Clamp },
            new XbxPass { TextureChecksum = Poster, BlendMode = mode }
        ], 0.5f, Square, Square);

        var surface = Assert.Single(document.Meshes).Primitives[^1];
        var look = document.Materials[surface.MaterialIndex];
        Assert.Equal(ModelAlphaMode.Blend, look.AlphaMode);
        using var picture = Image.Load<Rgba32>(document.Textures[look.TextureIndex!.Value].PngBytes!);
        Assert.Equal(2, surface.Indices.Length / 3);
        AssertAlpha(clear, new Vector2(0.1f, 0.9f));
        AssertAlpha(clear, new Vector2(0.9f, 0.1f));
        AssertAlpha(solid, new Vector2(0.9f, 0.9f));

        void AssertAlpha(int expected, Vector2 place)
        {
            // The square's corners are at the places of its picture, so the painted one is found through them.
            var origin = Corner(Vector2.Zero);
            var at = origin.TexCoord + (Corner(Vector2.UnitX).TexCoord - origin.TexCoord) * place.X + (Corner(Vector2.UnitY).TexCoord - origin.TexCoord) * place.Y;
            var pixel = picture[(int)(at.X * picture.Width), (int)(at.Y * picture.Height)];
            Assert.Equal(Green.G, pixel.G);
            Assert.InRange(pixel.A * origin.Color.W, expected - 3, expected + 3);
        }

        ModelVertex Corner(Vector2 place) =>
            surface.Vertices.First(corner => new Vector2(corner.Position.X, corner.Position.Y) == place);
    }

    private static void AssertLook(ModelDocument document, ModelPrimitive surface, ModelAlphaMode mode, Rgba32 color, Vector2[] places)
    {
        var look = document.Materials[surface.MaterialIndex];
        Assert.Equal(mode, look.AlphaMode);
        Assert.All(Pixels(document, look), pixel => Assert.Equal(color, pixel));
        Assert.Equal(places.ToHashSet(), surface.Vertices.Select(static corner => corner.TexCoord).ToHashSet());
        Assert.Equal(6, surface.Indices.Length);
    }

    private static Rgba32[] Pixels(ModelDocument document, RenderMaterial look)
    {
        using var picture = Image.Load<Rgba32>(document.Textures[look.TextureIndex!.Value].PngBytes!);
        var pixels = new Rgba32[picture.Width * picture.Height];
        picture.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static ModelDocument Convert(XbxPass[] passes, float alpha, params Vector2[][] further)
    {
        var scene = new ParsedXbxScene
        {
            Materials = [new XbxMaterial { Checksum = 1, NumPasses = passes.Length, Passes = passes }],
            Sectors =
            [
                new XbxSector
                {
                    Checksum = 2,
                    Meshes =
                    [
                        new XbxMesh
                        {
                            MaterialChecksum = 1,
                            Vertices =
                            [
                                .. Square.Select(place => new XbxVertex
                                {
                                    Position = new Vector3(place, 0), TexCoord = place, Color = new Vector4(1, 1, 1, alpha), HasColor = true
                                })
                            ],
                            ExtraTexCoords = further,
                            FaceIndices = [0, 1, 2, 3]
                        }
                    ]
                }
            ],
            Links = []
        };
        var document = new ModelDocument { Name = "wall", SourceKind = ModelSourceKind.XbxScene };
        document.Materials.Add(new RenderMaterial { Name = "wall" });
        XbxGeometryWriter.PopulateXbxScene(document, scene, static checksum => checksum switch
        {
            Wall => Picture(static (_, _) => Red),
            Poster => Picture(static (_, _) => Green),
            Mask => Picture(static (x, y) => new Rgba32(0, 0, 255, (byte)(x < 8 || y < 8 ? 0 : 255))),
            _ => null
        });
        return document;
    }

    private static byte[] Picture(Func<int, int, Rgba32> color)
    {
        using var picture = new Image<Rgba32>(16, 16);
        for (var i = 0; i < 256; i++)
        {
            picture[i % 16, i / 16] = color(i % 16, i / 16);
        }

        using var stream = new MemoryStream();
        picture.SaveAsPng(stream);
        return stream.ToArray();
    }
}
