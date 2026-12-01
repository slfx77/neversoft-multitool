// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class ProvingGroundXenParkSceneFileTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailWarehousePreservesTheBaseMaterialsAndEffectMeshInputs()
    {
        var dataRoot = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)", "DATA");
        var package = Path.Combine(dataRoot, "COMPRESSED", "ZONES", "z_crib_Default.pak.xen");
        var library = Path.Combine(dataRoot, "FXFILES", "MaterialLibrary.bin.xen");
        Assert.SkipWhen(!File.Exists(package) || !File.Exists(library), "Retail Proving Ground Xbox 360 Warehouse is unavailable.");
        using var archive = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var entry = Assert.Single(backend.Entries, member => member.PakFullNameChecksum == 0x8864B978u);
        Assert.Equal(0x2C3B5ADCu, entry.PakTypeHash);
        Assert.Equal(0x2FA5BD2Au, entry.PakParentChecksum);

        var token = TestContext.Current.CancellationToken;
        var scene = backend.ReadEntryBytes(entry);
        var materials = ProvingGroundXenParkMaterials.Read(scene, File.ReadAllBytes(library), token);
        var warehouse = ProvingGroundXenParkSceneFile.Parse(scene, materials, token);
        Assert.Equal(37, warehouse.Sectors.Length);
        Assert.Equal(6099, warehouse.TotalTriangles);
        var draws = warehouse.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(59, draws.Length);
        Assert.Equal(34, draws.Count(draw => materials[draw.MaterialChecksum].NextGenXen?.DiffuseTextureIndex is not null));

        var decal = Assert.Single(draws, draw => draw.MaterialChecksum == 0xA6FE10BDu);
        Assert.Equal(136, decal.TriangleCount);
        var decalMaterial = materials[decal.MaterialChecksum];
        var decalShader = Assert.IsType<NextGenXenMaterialInfo>(decalMaterial.NextGenXen);
        Assert.Equal(0x2269508Bu, decalShader.ShaderChecksum);
        Assert.Equal(0, decalShader.DiffuseTextureIndex);
        Assert.Equal(0, decalMaterial.ProvingGroundDiffuseUv);
        Assert.Equal(1f, decalMaterial.ProvingGroundDiffuseTiling);
        Assert.Equal(0x07DAA5F7u, Assert.Single(decalMaterial.Passes).TextureChecksum);
        var (diffuseUvs, _) = ProvingGroundXenParkUvs.Select(decal, decalMaterial);
        Assert.Equal(decal.Vertices.Select(static vertex => vertex.TexCoord), diffuseUvs);

        var softEdge = Assert.Single(draws, draw => draw.MaterialChecksum == 0xA9B46BC4u);
        Assert.Equal(64, softEdge.Vertices.Length);
        Assert.Equal(32, softEdge.TriangleCount);
        Assert.Equal((ushort?)0x002A, softEdge.P8XenUvDeclarations);
        Assert.Equal(64, softEdge.ExtraTexCoords[0].Length);
        Assert.Equal(64, softEdge.ExtraTexCoords[1].Length);

        var billboards = draws.Where(draw => draw.MaterialChecksum == 0x8A94610Fu).ToArray();
        Assert.Equal(24, billboards.Length);
        Assert.All(billboards, draw =>
        {
            Assert.Equal(4, draw.Vertices.Length);
            Assert.Equal(2, draw.TriangleCount);
            Assert.All(draw.Vertices, vertex => Assert.False(vertex.HasNormal));
            var pivot = Assert.IsType<Vector3>(draw.ProvingGroundBillboardPivot);
            Assert.True(float.IsFinite(pivot.X) && float.IsFinite(pivot.Y) && float.IsFinite(pivot.Z));
        });
        var expectedPivot = new Vector3(400.16278f, 9.366833f, -563.31573f);
        var first = Assert.Single(billboards, draw => draw.ProvingGroundBillboardPivot is { } pivot &&
            Vector3.Distance(pivot, expectedPivot) < 0.0001f);
        Assert.Equal(new ushort[] { 0, 1, 2, 1, 3, 2 }, first.FaceIndices);
        Assert.Equal(new float[] { 0, 0, 1, 1 }, first.Vertices.Select(vertex => vertex.Color.W));
    }

    [CorpusFact]
    public void LoungePreservesRigidGeometryAndRequiresBothAllocationHeaders()
    {
        var dataRoot = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)", "DATA");
        var package = Path.Combine(dataRoot, "COMPRESSED", "ZONES", "z_crib.pak.xen");
        var library = Path.Combine(dataRoot, "FXFILES", "MaterialLibrary.bin.xen");
        Assert.SkipWhen(!File.Exists(package) || !File.Exists(library), "Retail Proving Ground Xbox 360 Lounge is unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var fs = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(fs);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(fs);
        Assert.NotNull(backend);
        var entry = Assert.Single(backend.Entries, e => e.PakFullNameChecksum == 0x3F19314Au);
        Assert.Equal(0x2C3B5ADCu, entry.PakTypeHash);
        Assert.Equal(0x98D83518u, entry.PakParentChecksum);
        var bytes = new ArchiveAssetSource(backend, entry).ReadBytes();
        var materials = ProvingGroundXenParkMaterials.Read(bytes, File.ReadAllBytes(library), token);
        var park = ProvingGroundXenParkSceneFile.Parse(bytes, materials, token);

        Assert.Equal(51, park.Materials.Length);
        Assert.Equal(36, park.Sectors.Length);
        Assert.Equal(0xF4FB4F48u, park.Sectors[0].Checksum);
        Assert.Equal(2164, park.TotalVertices);
        Assert.Equal(1315, park.TotalTriangles);
        var draws = park.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(63, draws.Length);
        Assert.Equal(46, draws.Select(draw => draw.MaterialChecksum).Distinct().Count());
        Assert.Equal((ushort?)0x0AAA, draws[0].P8XenUvDeclarations);
        var first = draws[0].Vertices[0];
        Assert.Equal(new Vector3(371.93985f, 0.0675278455f, -553.52069f), first.Position);
        Assert.True(first.HasNormal);
        Assert.Equal(Vector3.UnitY, first.Normal);
        Assert.Equal(new Vector2(1.015625f, 1.025390625f), first.TexCoord);
        Assert.Equal(new Vector4(255, 136, 30, 255) / 255f, draws[3].Vertices[0].Color);
        Assert.Equal((ushort?)0x0828, draws[1].P8XenUvDeclarations);
        Assert.Equal(new Vector2(0.00049972534f, 0.99951171875f), draws[1].ExtraTexCoords[0][0]);
        Assert.Empty(draws[1].ExtraTexCoords[2]);
        Assert.Equal(16, draws.Count(draw => draw.P8XenUvDeclarations is { } mask && (mask & 2) == 0));

        // Retail draw 0 stores a 32-byte header and four 44-byte vertices at 0x8440,
        // followed by a reversed copy of the header. Damage the second copy only.
        const int vertexHeader = 0x8440;
        const int indexHeader = vertexHeader + 0x20 + 4 * 44;
        bytes[indexHeader + 1] ^= 1;
        var failure = Assert.Throws<InvalidDataException>(() => ProvingGroundXenParkSceneFile.Parse(bytes, materials, token));
        Assert.Contains("reversed vertex declaration", failure.Message);

        // Even a matching pair cannot move UV0 to UV1 against the mesh's own lane mask.
        bytes[indexHeader + 1] ^= 1;
        bytes[vertexHeader + 19] = 1;
        bytes[indexHeader + (31 - 19)] = 1;
        failure = Assert.Throws<InvalidDataException>(() => ProvingGroundXenParkSceneFile.Parse(bytes, materials, token));
        Assert.Contains("rigid draw declaration", failure.Message);
    }
}
