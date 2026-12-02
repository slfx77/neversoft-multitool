// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Project8XenRigidSceneFileTests(TestPaths paths)
{
    private const string RetailBuild = "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";

    [Fact]
    public void XenonRigidUvsUseTheExtendedRangeOnEveryDeclaredLane()
    {
        var vertex = new byte[28];
        BinaryPrimitives.WriteUInt16BigEndian(vertex.AsSpan(20), 0x7FFF);
        BinaryPrimitives.WriteUInt16BigEndian(vertex.AsSpan(22), 0xFFFF);
        BinaryPrimitives.WriteUInt16BigEndian(vertex.AsSpan(24), 0x7C00);
        BinaryPrimitives.WriteUInt16BigEndian(vertex.AsSpan(26), 0x7BFF);
        var token = TestContext.Current.CancellationToken;

        var (xenon, extra) = NextGenRigidGeometry.ReadVertices(vertex, 0, 1, 28, 12, 16, 20, 0xA, 2, true,
            token, extendedRangeHalf: true);
        Assert.Equal(new Vector2(131_008f, -131_008f), Assert.Single(xenon).TexCoord);
        Assert.Equal(new Vector2(65_536f, 65_504f), Assert.Single(Assert.Single(extra)));

        var (ieee, ieeeExtra) = NextGenRigidGeometry.ReadVertices(vertex, 0, 1, 28, 12, 16, 20, 0xA, 2, true, token);
        Assert.True(float.IsNaN(Assert.Single(ieee).TexCoord.X));
        Assert.True(float.IsPositiveInfinity(Assert.Single(Assert.Single(ieeeExtra)).X));
    }

    [CorpusFact]
    public void RetailConcreteParkImportsAuthoredRigidGeometryFromTheSelectedArchiveEntry()
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", RetailBuild,
            "DATA", "COMPRESSED", "ZONES", "z_cretepark.pak.xen");
        Assert.SkipWhen(!File.Exists(path), "Retail Project 8 Xbox 360 Skate Park is unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var fs = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(fs);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(fs);
        Assert.NotNull(backend);
        Assert.Equal(24, backend.Entries.Count);
        Assert.Equal(5, backend.Entries.Count(e => e.PakFlags == 4));
        var entry = Assert.Single(backend.Entries, e => e.PakFullNameChecksum == 0x344C4166);
        var bank = Assert.Single(backend.Entries, e => e.PakFullNameChecksum == 0x938D4534);
        Assert.Equal(0x7EA7357Bu, entry.PakTypeHash);
        Assert.Equal(0x8BFA5E8Eu, bank.PakTypeHash);
        Assert.Equal(bank.PakFullNameChecksum, entry.PakParentChecksum);
        Assert.Equal(0xB6DDC4AAu, entry.PakAssetChecksum);
        var source = new ArchiveAssetSource(backend, entry);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "z_cretepark",
            SourceKind = ModelSourceKind.XbxScene, CancellationToken = token
        });
        Assert.True(document.PreserveVertexNormals);
        var native = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(native.IsP8XenRigid);
        var scene = native.Scene;
        Assert.Equal(301, scene.Materials.Length);
        Assert.Equal(352, scene.Sectors.Length);
        Assert.Equal(0x110391ADu, scene.Sectors[0].Checksum);
        Assert.Empty(scene.Sectors[142].Meshes);
        Assert.Equal(56_815, scene.TotalVertices);
        Assert.Equal(30_169, scene.TotalTriangles);
        var draws = scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(901, draws.Length);
        Assert.Equal((ushort?)0x2AAA, draws[0].P8XenUvDeclarations);
        Assert.Equal(new Vector3(0.22603816f, 0.15702927f, -0.2157175f), draws[0].Vertices[0].Position);
        Assert.Equal(new Vector2(0.007537842f, 0.99609375f), draws[0].Vertices[0].TexCoord);
        Assert.Equal(Vector3.UnitY, draws[18].Vertices[0].Normal);
        Assert.Equal(new Vector4(172, 176, 184, 255) / 255f, draws[37].Vertices[0].Color);
        // The original UV3 words 7FFF 3C00 use Xenos extended-range half values.
        Assert.Equal(new Vector2(131_008f, 1f), draws[19].ExtraTexCoords[2][0]);
        Assert.Equal((ushort?)0x0A28, draws[726].P8XenUvDeclarations);
        Assert.Empty(draws[726].ExtraTexCoords[2]);
        Assert.Equal(new Vector2(-1, 1.3857421875f), draws[726].ExtraTexCoords[0][0]);
        Assert.Contains(document.Meshes.SelectMany(mesh => mesh.Primitives), p => p.SecondaryTexCoords is { Length: > 0 });

        var material = Assert.Single(scene.Materials, m => m.Checksum == 0x89B10679);
        Assert.NotNull(material.NextGenXen);
        Assert.Equal(0xA61354DBu, material.NextGenXen.ShaderChecksum);
        Assert.Equal(0xF8D3475Fu, Assert.Single(material.NextGenXen.TextureChecksums));
        Assert.Null(material.NextGenXen.DiffuseTextureIndex);

        var bytes = source.ReadBytes();
        Assert.Null(Project8XenRigidSceneFile.TryParse("lookalike.skin.xen", bytes, token));
        bytes[0x349D0 + 0x1F] = 0; // The first draw no longer declares the proven rigid stream.
        var fallback = NextGenSceneAssetRouter.Parse(source.EntryName, bytes);
        Assert.False(fallback.IsP8XenRigid);
        Assert.True(fallback.Scene.TotalVertices > 0);
    }

    [CorpusTheory]
    [InlineData("z_training", 0x46DD005Eu, 425, 1, 76, 84, 1)]
    [InlineData("z_citypark", 0xF8F44D9Bu, 968, 895, 932, 752, 2)]
    [InlineData("z_bedroom", 0xAB0B6E29u, 147, 111, 36, 38, 2)]
    public void RetailDrawsWithoutUvDeclarationsKeepTheirOriginalGeometry(string zone, uint key,
        int drawCount, int drawIndex, int vertexCount, int triangleCount, int drawsWithoutUvs)
    {
        var token = TestContext.Current.CancellationToken;
        var (name, data) = ReadRetailScene(zone, key);
        var scene = Project8XenRigidSceneFile.TryParse(name, data, token);
        Assert.NotNull(scene);
        var draws = scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(drawCount, draws.Length);
        Assert.Equal(drawsWithoutUvs, draws.Count(draw => draw.P8XenUvDeclarations == 0));
        var selected = draws[drawIndex];
        Assert.Equal((ushort?)0, selected.P8XenUvDeclarations);
        Assert.Empty(selected.ExtraTexCoords);
        Assert.Equal(vertexCount, selected.Vertices.Length);
        Assert.Equal(triangleCount, selected.TriangleCount);
        Assert.All(selected.Vertices, vertex => Assert.True(vertex.HasNormal && vertex.HasColor));
    }

    [CorpusFact]
    public void RetailOutsideSchoolKeepsNineExtendedAttributeDraws()
    {
        var token = TestContext.Current.CancellationToken;
        var (name, data) = ReadRetailScene("z_outschool", 0x2D68C9E0u);
        var scene = Project8XenRigidSceneFile.TryParse(name, data, token);
        Assert.NotNull(scene);
        var draws = scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(941, draws.Length);
        Assert.All(Enumerable.Range(832, 8).Append(899), index =>
        {
            var draw = draws[index];
            Assert.Equal(0x259F20B8u, draw.MaterialChecksum);
            Assert.Equal((ushort?)0x02AA, draw.P8XenUvDeclarations);
            Assert.Equal(4, draw.Vertices.Length);
            Assert.Equal(2, draw.TriangleCount);
            Assert.Equal(4, draw.ExtraTexCoords.Length);
            Assert.All(draw.ExtraTexCoords, lane => Assert.Equal(4, lane.Length));
        });

        Assert.True(NextGenSceneHeader.TryFindSceneOffset(data, out var header));
        Assert.True(NextGenMeshTable.TryFindExact(data, header, out var table, out _));
        var firstExtendedDraw = table + 832 * NextGenSceneBinary.SMeshRecordSize;
        data[firstExtendedDraw + 0x1E] = 0x10;
        Assert.Null(Project8XenRigidSceneFile.TryParse(name, data, token));
    }

    [CorpusTheory]
    [InlineData("z_inschool", 0xBFD92AA9u, 1153, 528, 38, 38, 131_008f)]
    [InlineData("z_parking", 0xDDC88B37u, 782, 279, 487, 3, 131_008f)]
    [InlineData("z_shops", 0x0875D0C9u, 1455, 1454, 6, 3, -131_008f)]
    public void RetailExtendedRangePrimaryUvsRemainFiniteAndKeepTheirSigns(string zone, uint key,
        int drawCount, int drawIndex, int vertexCount, int wideUvCount, float expectedU)
    {
        var token = TestContext.Current.CancellationToken;
        var (name, data) = ReadRetailScene(zone, key);
        var scene = Project8XenRigidSceneFile.TryParse(name, data, token);
        Assert.NotNull(scene);
        var draws = scene.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(drawCount, draws.Length);
        var draw = draws[drawIndex];
        Assert.Equal(vertexCount, draw.Vertices.Length);
        Assert.All(draw.Vertices, vertex =>
            Assert.True(float.IsFinite(vertex.TexCoord.X) && float.IsFinite(vertex.TexCoord.Y)));
        var wideUvs = draw.Vertices.Select(vertex => vertex.TexCoord)
            .Where(uv => MathF.Abs(uv.X) > 65_504f || MathF.Abs(uv.Y) > 65_504f).ToArray();
        Assert.Equal(wideUvCount, wideUvs.Length);
        Assert.All(wideUvs, uv => Assert.Equal(new Vector2(expectedU, -131_008f), uv));
    }

    private (string Name, byte[] Data) ReadRetailScene(string zone, uint key)
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", RetailBuild,
            "DATA", "COMPRESSED", "ZONES", zone + ".pak.xen");
        Assert.SkipWhen(!File.Exists(path), $"Retail Project 8 Xbox 360 package {zone} is unavailable.");
        using var fs = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(fs);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(fs);
        Assert.NotNull(backend);
        var member = Assert.Single(backend.Entries, entry => entry.PakFullNameChecksum == key);
        return (member.Name, backend.ReadEntryBytes(member));
    }
}
