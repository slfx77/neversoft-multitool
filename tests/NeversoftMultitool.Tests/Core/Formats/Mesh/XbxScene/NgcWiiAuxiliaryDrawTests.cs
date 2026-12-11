// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using SharpGLTF.Schema2;
using ConsoleScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NgcWiiAuxiliaryDrawTests(TestPaths paths)
{
    private const string DownhillJamWii = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";

    [CorpusTheory]
    [InlineData("z_mp10", 17_655)]
    [InlineData("z_edn13", 7_298)]
    [InlineData("z_Med04", 32_480)]
    public void AuxiliarySamplerDrawsRetainTheirIndexedGeometry(string zone, int triangles)
    {
        var scene = NgcSceneFile.Parse(ReadOriginalZone(zone), out var wii);

        Assert.True(wii);
        Assert.Equal(triangles, scene.TotalTriangles);
    }

    [CorpusFact]
    public void MpTenNbtDrawUsesFirstNormalAndReadsColorAndUvAfterAllThreeIndices()
    {
        var scene = NgcSceneFile.Parse(ReadOriginalZone("z_mp10"), out var wii);
        Assert.True(wii);
        var mesh = Assert.Single(scene.Sectors[56].Meshes, static mesh => mesh.MaterialChecksum == 0x6B479D96u);
        var vertex = mesh.Vertices[0];

        Assert.Equal(47, mesh.FaceIndices.Length / 3);
        Assert.Equal(new Vector3(-16_158.5f, -50_016.9375f, -90_675.625f), vertex.Position);
        Assert.True(vertex.HasNormal);
        Assert.Equal(new Vector3(-13_018f, 8_557f, 5_072f) / 16_384f, vertex.Normal);
        Assert.Equal(new Vector4(139f, 140f, 109f, 255f) / 128f, vertex.Color);
        Assert.Equal(new Vector2(7_116f / 1_024f, 1f - 1_417f / 1_024f), vertex.TexCoord);
    }

    [CorpusFact]
    public void AlpineAuxiliaryDrawPreservesBothAuthoredTextureCoordinatesInBothExportPaths()
    {
        var zone = NgcSceneFile.Parse(ReadOriginalZone("z_alp08"), out var wii);
        Assert.True(wii);
        var mediumPrecision = Assert.Single(zone.Sectors[2].Meshes, static mesh => mesh.MaterialChecksum == 0x1CB7BAD3u);
        Assert.Contains(mediumPrecision.Vertices, static vertex => vertex.TexCoord == new Vector2(-526f / 256f, 1f + 30f / 256f));
        var lowPrecision = Assert.Single(zone.Sectors[112].Meshes, static mesh => mesh.MaterialChecksum == 0x107786ADu);
        Assert.Contains(lowPrecision.Vertices, static vertex => vertex.TexCoord == new Vector2(694f / 64f, 1f - 1100f / 64f));
        var sector = zone.Sectors[142];
        var draw = Assert.Single(sector.Meshes, static mesh => mesh.MaterialChecksum == 0x165771BEu);
        // Vertex format 7 binds two signed S/T pairs with ten fractional bits.
        var uv0 = new Vector2(947f / 1024f, 1f - 1257f / 1024f);
        var uv1 = new Vector2(1034f / 1024f, 1f - 1773f / 1024f);
        Assert.Equal(draw.Vertices.Length, Assert.Single(draw.ExtraTexCoords).Length);
        Assert.Contains(draw.FaceIndices, index => draw.Vertices[index].TexCoord == uv0 && draw.ExtraTexCoords[0][index] == uv1);

        var scene = new ConsoleScene
        {
            Materials = [Assert.Single(zone.Materials, material => material.Checksum == draw.MaterialChecksum)],
            Sectors = [new XbxSector { Checksum = sector.Checksum, Meshes = [draw] }],
            NgcPositionPools = zone.NgcPositionPools,
            Links = []
        };
        var document = new ModelDocument { Name = "Alps", SourceKind = ModelSourceKind.XbxScene };
        var materialStart = MeshModelParser.AppendXbxMaterials(document, scene);
        XbxGeometryWriter.PopulateXbxScene(document, scene, null, materialStartIndex: materialStart);
        var primitive = Assert.Single(Assert.Single(document.Meshes).Primitives);
        var coordinates = Assert.IsType<Vector2[]>(primitive.SecondaryTexCoords);
        Assert.Contains(uv1, coordinates);

        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        using var glbStream = new MemoryStream(bytes, writable: false);
        var glb = ModelRoot.ReadGLB(glbStream);
        var drawInGlb = Assert.Single(Assert.Single(glb.LogicalMeshes).Primitives);
        Assert.Contains(uv1, drawInGlb.GetVertexAccessor("TEXCOORD_1").AsVector2Array());

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "alps.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifest = JsonDocument.Parse(archive.GetEntry("manifest.json")!.Open());
        var buffer = manifest.RootElement.GetProperty("Meshes")[0].GetProperty("Primitives")[0]
            .GetProperty("SecondaryTexCoordBuffer").GetString()!;
        using var reader = new BinaryReader(archive.GetEntry(buffer)!.Open());
        foreach (var coordinate in coordinates)
        {
            Assert.Equal(coordinate, new Vector2(reader.ReadSingle(), reader.ReadSingle()));
        }
        Assert.Equal(-1, reader.BaseStream.ReadByte());
    }

    [Fact]
    public void ExplicitWiiTextureFormatsSetEachFixedPointDivisor()
    {
        const uint tex0 = (7u | (4u << 4)) << 21;
        const uint tex1 = 7u | (9u << 4);
        var layout = NgcTextureCoordinates.Layout.ReadWii(7, 0b0011, tex0, tex1, "test draw");

        Assert.Equal(16f, layout.Divisor(0));
        Assert.Equal(512f, layout.Divisor(1));
        Assert.Throws<InvalidDataException>(() =>
            NgcTextureCoordinates.Layout.ReadWii(7, 0b0011, tex0, 9u, "test draw"));
    }

    [CorpusFact]
    public void AlpineSecondaryCoordinateSeamUsesDistinctCompactVertices()
    {
        var scene = NgcSceneFile.Parse(ReadOriginalZone("z_alp015"), out var wii);
        Assert.True(wii);
        var draw = Assert.Single(scene.Sectors[1].Meshes, static mesh => mesh.MaterialChecksum == 0xC78D0E21u);
        var tex1 = Assert.Single(draw.ExtraTexCoords);
        var uv0 = new Vector2(192f / 1024f, 1f - 2424f / 1024f);
        var candidates = draw.Vertices.Select((vertex, i) => (Vertex: vertex, Uv1: tex1[i]))
            .Where(item => item.Vertex.TexCoord == uv0).ToArray();
        var first = new Vector2(3461f / 1024f, 1f + 19f / 1024f);
        var second = new Vector2(2059f / 1024f, 1f - 2669f / 1024f);
        Assert.Contains(candidates, a => a.Uv1 == first && candidates.Any(b => b.Uv1 == second &&
            a.Vertex.Position == b.Vertex.Position && a.Vertex.Normal == b.Vertex.Normal && a.Vertex.Color == b.Vertex.Color));
    }

    [CorpusFact]
    public void AuxiliaryTexturePatchCannotBorrowCommandsFromAnotherDisplayList()
    {
        var data = ReadOriginalZone("z_mp10");
        // The first live auxiliary slot points at offset 40 in its own 96-byte list.
        var slot = data.AsSpan(0x558 + 24);
        Assert.Equal((ushort)40, BinaryPrimitives.ReadUInt16BigEndian(slot));
        BinaryPrimitives.WriteUInt16BigEndian(slot, 95);

        Assert.False(NgcSceneFile.TryParse(data, out _));
    }

    private byte[] ReadOriginalZone(string zone)
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(DownhillJamWii),
            "worlds", "worldZones", zone, zone.ToLowerInvariant() + ".pak.ngc");
        Assert.SkipUnless(File.Exists(path), "The original Downhill Jam Wii zone is unavailable.");
        using var stream = File.OpenRead(path);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(stream, TestContext.Current.CancellationToken);
        var geometry = Assert.Single(entries, static entry => entry.PakTypeHash == 0x7EA7357Bu);
        return DhjWiiGhostAppearance.ReadMember(stream, geometry, checked((int)geometry.Size));
    }
}
