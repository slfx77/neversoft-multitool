// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class ProvingGroundXenParkSceneFileTests(TestPaths paths)
{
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
