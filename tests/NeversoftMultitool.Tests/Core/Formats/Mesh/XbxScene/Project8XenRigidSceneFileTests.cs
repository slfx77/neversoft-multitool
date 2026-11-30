// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class Project8XenRigidSceneFileTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailConcreteParkImportsAuthoredRigidGeometryFromTheSelectedArchiveEntry()
    {
        var path = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (2006-11-7, X360 - Final)",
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
        Assert.True(float.IsNaN(draws[19].ExtraTexCoords[2][0].X));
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
}
