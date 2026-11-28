// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Project8Ps3ParkSceneFileTests(TestPaths paths)
{
    private const int Scene = 0x470;
    private const int Geometry = Scene + 0xE0;
    private const int Mesh = Geometry + 0x60;
    private static readonly ushort[] FirstRetailFaces = [7, 5, 6, 6, 8, 9];
    private static readonly ushort[] OneTriangle = [0, 1, 2];

    [CorpusFact]
    public void RetailConcreteParkRetainsDeclaredSectorsDrawsAndOriginalVertexChannels()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var input = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "ZONES", "z_cretepark.pak.ps3");
        Assert.SkipWhen(!File.Exists(input), "Retail Project 8 PS3 Concrete Park unavailable");
        var token = TestContext.Current.CancellationToken;
        using var owner = P8Ps3ParkSource.TryOpen(input, token);
        Assert.NotNull(owner);
        var parsed = Project8Ps3ParkSceneFile.Parse(owner.Main.ReadBytes(), owner.GeometryVram.ReadBytes(), token);
        var draws = parsed.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(352, parsed.Sectors.Length);
        Assert.Equal(901, draws.Length);
        Assert.Equal(56_815, parsed.TotalVertices);
        Assert.Equal(30_169, parsed.TotalTriangles);
        Assert.Equal(0x110391ADu, parsed.Sectors[0].Checksum);
        Assert.Equal(3, parsed.Sectors[0].Meshes.Length);
        Assert.Equal(0xB0550EF0u, parsed.Sectors[142].Checksum);
        Assert.Empty(parsed.Sectors[142].Meshes);
        Assert.All(parsed.Sectors, sector => Assert.False(sector.IsSkinned));
        Assert.Equal(0x6EDD9951u, draws[0].MaterialChecksum);
        Assert.Equal((ushort?)0x2AAA, draws[0].P8Ps3UvDeclarations);
        Assert.Equal(6, draws[0].ExtraTexCoords.Length);
        Assert.Equal(FirstRetailFaces, draws[0].FaceIndices[..6]);
        var first = draws[0].Vertices[0];
        Assert.Equal(new Vector3(0.22603816f, 0.15702927f, -0.2157175f), first.Position);
        Assert.Equal(new Vector2(0.007537842f, 0.99609375f), first.TexCoord);
        Assert.Equal(new Vector2(0f, 1f), draws[0].ExtraTexCoords[5][0]);
        Assert.Equal(Vector3.UnitY, draws[18].Vertices[0].Normal);
        Assert.Equal(new Vector4(172, 176, 184, 255) / 255f, draws[37].Vertices[0].Color);
        Assert.Equal((ushort?)0xA28, draws[726].P8Ps3UvDeclarations);
        Assert.Equal(0x1C170BDBu, draws[726].MaterialChecksum);
        Assert.Equal(new Vector2(-1f, 1.3857421875f), draws[726].ExtraTexCoords[0][0]);
        Assert.Empty(draws[726].ExtraTexCoords[2]);
        // An unused stored half is nonfinite in the original. The source reader preserves it.
        Assert.True(float.IsNaN(draws[19].ExtraTexCoords[2][0].X));

        // Exercise the ordinary model writer with one doubled Pass0 diffuse
        // and one sparse declaration whose Pass1 diffuse occupies physical UV1.
        var selected = new ParsedScene
        {
            Materials = parsed.Materials,
            Sectors = [new XbxSector { Meshes = [draws[588], draws[726]] }],
            Links = []
        };
        var document = new ModelDocument { Name = "original UV bindings" };
        MeshModelParser.AppendXbxMaterials(document, selected);
        XbxGeometryWriter.PopulateXbxScene(document, selected, null);
        var scaled = Assert.Single(document.Meshes[0].Primitives);
        var promoted = Assert.Single(document.Meshes[1].Primitives);
        Assert.Equal(new Vector2(6.23828125f, 0.2001953125f), scaled.Vertices[0].TexCoord);
        Assert.Equal(new Vector2(-0.55517578125f, 0.00048828125f), promoted.Vertices[0].TexCoord);
        Assert.NotNull(promoted.SecondaryTexCoords);
        Assert.Equal(new Vector2(1.48046875f, 1f), promoted.SecondaryTexCoords[0]);
    }

    [Fact]
    public void OneRigidDrawReadsZeroBasedVramAndItsOriginalStrip()
    {
        var (data, vram) = Triangle();
        var scene = Project8Ps3ParkSceneFile.Parse(data, vram, TestContext.Current.CancellationToken);
        var draw = Assert.Single(Assert.Single(scene.Sectors).Meshes);
        Assert.Equal(OneTriangle, draw.FaceIndices);
        Assert.Equal(Vector3.UnitX, draw.Vertices[1].Position);
        Assert.Equal(XbxNativeSkinProfile.None, scene.NativeSkinProfile);
    }

    [Theory]
    [InlineData(0x60, 0x100u)] // Descriptor-bearing native skin
    [InlineData(0x40, 0xFFFFFFF0u)] // Offset overflows a 32-bit sum
    [InlineData(0x4C, 71u)] // Truncated interleaved stream
    [InlineData(0x5C, 68u)] // Index stream overlaps vertices
    [InlineData(0x18, 0x00010078u)] // Unsupported vertex type in UV slot zero
    [InlineData(0x14, 0xDEADBEEFu)] // Unowned material
    public void OtherStreamLayoutsAndBadDrawReferencesAreRejected(int field, uint value)
    {
        var (data, vram) = Triangle();
        Put(data, Mesh + field, value);
        Assert.Throws<InvalidDataException>(() =>
            Project8Ps3ParkSceneFile.Parse(data, vram, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void EverySectorRangeAndStripIndexMustBeOwned()
    {
        var (data, vram) = Triangle();
        Put(data, Geometry + 0x48, 1);
        Assert.Throws<InvalidDataException>(() =>
            Project8Ps3ParkSceneFile.Parse(data, vram, TestContext.Current.CancellationToken));
        Put(data, Geometry + 0x48, 0);
        vram[^1] = 3;
        Assert.Throws<InvalidDataException>(() =>
            Project8Ps3ParkSceneFile.Parse(data, vram, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            Project8Ps3ParkSceneFile.Parse(data, vram, new CancellationToken(true)));
    }

    private static (byte[] Scene, byte[] Vram) Triangle()
    {
        // One short zero-key terminal material, one sector, one CGeom, and one rigid draw.
        var data = new byte[Mesh + 128];
        for (var i = 4; i < 0x20; i += 4)
        {
            Put(data, i, 0xFAAABACA);
        }
        Put(data, 0x20, 0x03100001);
        Put(data, 0x24, 0x434);
        Put(data, 0x30 + 0x40C, 0x424);
        Put(data, 0x454, 0xBABEFACE);
        Put(data, 0x458, Scene - 0x45C);
        Put(data, Scene + 0x4C, 1);
        Put(data, Scene + 0x6C, 1);
        Put(data, Scene + 0x70, 0x90);
        Put(data, Scene + 0x74, Geometry - Scene);
        Put(data, Scene + 0x80, Mesh - Scene);
        Put(data, Geometry + 0x4C, 1);
        Put(data, Mesh + 0x0C, 0x40000000); // Sphere radius 2
        Put(data, Mesh + 0x18, 0x00020078);
        Put(data, Mesh + 0x1C, 0x0C001410);
        Put(data, Mesh + 0x24, 0x00030003);
        Put(data, Mesh + 0x4C, 72);
        Put(data, Mesh + 0x58, 0x01001800);
        Put(data, Mesh + 0x5C, 72);
        Put(data, Mesh + 0x60, uint.MaxValue);
        var vram = new byte[78];
        Put(vram, 24, 0x3F800000); // Position (1,0,0)
        Put(vram, 52, 0x3F800000); // Position (0,1,0)
        vram[75] = 1;
        vram[77] = 2;
        return (data, vram);
    }

    private static void Put(byte[] bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
