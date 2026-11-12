using System.Buffers.Binary;
using System.IO.Hashing;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Scene;

public sealed class Ps2SceneGltfWriterTests
{
    [Fact]
    public void Write_RigidMesh_UsesOddOutputSlotParity()
    {
        var scene = new ParsedPs2Scene
        {
            MaterialVersion = 0,
            MeshVersion = 0,
            VertexVersion = 0,
            Materials =
            [
                new Ps2Material
                {
                    Checksum = 0x12345678
                }
            ],
            MeshGroups =
            [
                new Ps2MeshGroup
                {
                    Checksum = 0x11111111,
                    Meshes =
                    [
                        new Ps2Mesh
                        {
                            Checksum = 0x12345678,
                            MaterialChecksum = 0x12345678,
                            StartsOnOddOutputSlot = true,
                            Vertices =
                            [
                                MakeVertex(0, 0),
                                MakeVertex(1, 0),
                                MakeVertex(0, 1),
                                MakeVertex(1, 1)
                            ]
                        }
                    ]
                }
            ]
        };

        var tempDir = Path.Combine(Path.GetTempPath(),
            "NsMultitool_Test_Ps2Parity_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempDir);
            var outputFile = Path.Combine(tempDir, "odd_parity.glb");

            var triangles = Ps2SceneGltfWriter.Write(scene, outputFile);

            Assert.Equal(2, triangles);
            Assert.True(File.Exists(outputFile), "GLB file was not created");

            var model = ModelRoot.Load(outputFile);
            var primitive = model.LogicalMeshes.Single().Primitives.Single();
            var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array().ToArray();
            var indices = primitive.IndexAccessor!.AsIndicesArray().ToArray();

            Assert.True(indices.Length >= 3, "Expected at least one triangle");

            var a = positions[(int)indices[0]];
            var b = positions[(int)indices[1]];
            var c = positions[(int)indices[2]];
            var normalZ = Vector3.Cross(b - a, c - a).Z;

            Assert.True(normalZ < 0, $"Expected odd-parity first triangle winding, got normal Z {normalZ}");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void AddTriangleStrip_ResetOnRestart_SuppressesCrossStripTriangles()
    {
        var mesh = new MeshBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty>("restart_test");
        var prim = mesh.UsePrimitive(new MaterialBuilder("mat"));
        var verts = new[]
        {
            MakeVertex(0, 0, true),
            MakeVertex(1, 0),
            MakeVertex(0, 1),
            MakeVertex(100, 100, true),
            MakeVertex(101, 100),
            MakeVertex(100, 101)
        };

        var triangles = Ps2SceneGltfWriter.AddTriangleStrip(prim, verts, resetOnRestart: true);

        Assert.Equal(2, triangles);
    }

    /// <summary>Only complete RGBA equality suppresses a small placeholder; retained images stay byte-exact.</summary>
    [Theory]
    [InlineData("opaque-solid", true)]
    [InlineData("transparent-solid", true)]
    [InlineData("alpha-only", false)]
    [InlineData("transparent-rgb", false)]
    [InlineData("second-row-color", false)]
    public void Build_PlaceholderScanPreservesAllChannelsAndMaterialCache(string kind, bool placeholder)
    {
        Rgba32 first = kind.StartsWith("transparent", StringComparison.Ordinal)
            ? new(19, 53, 91, 0) : new(19, 53, 91, 255);
        var pixels = new[] { first, first, first, first };
        if (kind == "alpha-only") pixels[3] = new(first.R, first.G, first.B, 127);
        if (kind is "transparent-rgb" or "second-row-color")
            pixels[3] = new(20, first.G, first.B, first.A);
        var png = EncodePixels(pixels);
        Assert.True(png.Length <= 1024);
        var original = png.ToArray();
        using var independent = Image.Load<Rgba32>(png);
        var decoded = new Rgba32[4];
        independent.CopyPixelDataTo(decoded);
        Assert.Equal(pixels, decoded);
        Assert.Equal(placeholder, decoded.All(pixel => pixel == decoded[0]));

        var calls = 0;
        var (model, triangles) = Ps2SceneGltfWriter.Build(TexturedPair(), checksum =>
        {
            Assert.Equal(0x87654321u, checksum);
            calls++;
            return png;
        });
        Assert.Equal(1, calls);
        Assert.Equal(placeholder ? 0 : 2, triangles);
        Assert.Equal(original, png);
        if (placeholder)
        {
            Assert.Empty(model.LogicalMeshes);
            Assert.Empty(model.LogicalImages);
        }
        else
        {
            Assert.Equal(original, Assert.Single(model.LogicalImages).Content.Content.ToArray());
            var sampler = Assert.Single(model.LogicalTextureSamplers);
            Assert.Equal(TextureWrapMode.CLAMP_TO_EDGE, sampler.WrapS);
            Assert.Equal(TextureWrapMode.REPEAT, sampler.WrapT);
        }
    }

    /// <summary>The original encoded-size cutoff stays inclusive and preserves ancillary bytes above it.</summary>
    [Theory]
    [InlineData(1024, 0)]
    [InlineData(1025, 2)]
    public void Build_PlaceholderScanRetainsTheEncodedSizeBoundary(int encodedBytes, int expectedTriangles)
    {
        var pixel = new Rgba32(19, 53, 91, 255);
        var png = AddTextPadding(EncodePixels([pixel, pixel, pixel, pixel]), encodedBytes);
        Assert.Equal(encodedBytes, png.Length);
        using var independent = Image.Load<Rgba32>(png);
        Assert.Equal((2, 2), (independent.Width, independent.Height));
        Assert.Equal(pixel, independent[0, 0]);
        Assert.Equal(pixel, independent[1, 1]);
        var original = png.ToArray();
        var (model, triangles) = Ps2SceneGltfWriter.Build(TexturedPair(), _ => png);
        Assert.Equal(expectedTriangles, triangles);
        Assert.Equal(original, png);
        if (expectedTriangles != 0)
            Assert.Equal(original, Assert.Single(model.LogicalImages).Content.Content.ToArray());
    }

    /// <summary>Malformed later animation data is rejected before the first-frame placeholder shortcut.</summary>
    [Fact]
    public void Build_PlaceholderScanRejectsMalformedLaterFrame()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEAZAAAGDbW+gAAAA1JREFUeJxjENGwaQAAAcUA+QVQrMIAAAAaZmNUTAAAAAEAAAAAAAAAAQAAAAAAAAAAAAEAZAAAVKe8dgAAABFmZEFUAAAAAnicY2Bg+P8fAAMCAf/1e6XXAAAAAElFTkSuQmCC");
        Assert.True(png.Length <= 1024);
        var original = png.ToArray();
        Assert.Throws<InvalidDataException>(() => Ps2SceneGltfWriter.Build(TexturedPair(), _ => png));
        Assert.Equal(original, png);
    }

    /// <summary>Two separated triangles share one material so both retained and skipped cache entries are exercised.</summary>
    private static ParsedPs2Scene TexturedPair() => new()
    {
        MaterialVersion = 0, MeshVersion = 0, VertexVersion = 0,
        Materials = [new Ps2Material { Checksum = 0x12345678, TextureChecksum = 0x87654321,
            ClampUMode = 1, ClampVMode = 3 }],
        MeshGroups = [new Ps2MeshGroup
        {
            Checksum = 0x11111111,
            Meshes = [
                new Ps2Mesh { Checksum = 1, MaterialChecksum = 0x12345678,
                    Vertices = [MakeVertex(0, 0), MakeVertex(1, 0), MakeVertex(0, 1)] },
                new Ps2Mesh { Checksum = 2, MaterialChecksum = 0x12345678,
                    Vertices = [MakeVertex(2, 0), MakeVertex(3, 0), MakeVertex(2, 1)] }
            ]
        }]
    };

    /// <summary>Creates a small independent PNG fixture with literal straight-alpha pixel channels.</summary>
    private static byte[] EncodePixels(Rgba32[] pixels)
    {
        using var image = Image.LoadPixelData<Rgba32>(pixels, 2, 2);
        using var output = new MemoryStream();
        image.SaveAsPng(output);
        return output.ToArray();
    }

    /// <summary>Adds one valid uncompressed ancillary text chunk to test the exact encoded-size threshold.</summary>
    private static byte[] AddTextPadding(byte[] png, int length)
    {
        var payloadLength = length - png.Length - 12;
        Assert.True(payloadLength >= 4);
        var result = new byte[length];
        var chunkOffset = png.Length - 12;
        Assert.True(png.AsSpan(chunkOffset + 4, 4).SequenceEqual("IEND"u8));
        png.AsSpan(0, chunkOffset).CopyTo(result);
        var chunk = result.AsSpan(chunkOffset, payloadLength + 12);
        BinaryPrimitives.WriteInt32BigEndian(chunk, payloadLength);
        "tEXt"u8.CopyTo(chunk[4..]);
        "key\0"u8.CopyTo(chunk[8..]);
        chunk.Slice(12, payloadLength - 4).Fill((byte)'x');
        BinaryPrimitives.WriteUInt32BigEndian(chunk[(8 + payloadLength)..],
            Crc32.HashToUInt32(chunk.Slice(4, payloadLength + 4)));
        png.AsSpan(chunkOffset).CopyTo(result.AsSpan(length - 12));
        return result;
    }

    private static Ps2Vertex MakeVertex(float x, float y, bool isRestart = false)
    {
        return new Ps2Vertex(
            new Vector3(x, y, 0),
            Vector3.UnitZ,
            128, 128, 128, 128,
            0f, 0f,
            true,
            false,
            false,
            isRestart);
    }
}