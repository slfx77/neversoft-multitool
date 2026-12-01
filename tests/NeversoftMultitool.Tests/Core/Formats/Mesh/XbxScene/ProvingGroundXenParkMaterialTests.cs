// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class ProvingGroundXenParkMaterialTests(TestPaths paths)
{
    [CorpusFact]
    public void LoungeUsesItsXboxLibraryForBaseSamplerCoordinatesColorAndTiling()
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)", "DATA");
        var package = Path.Combine(data, "COMPRESSED", "ZONES", "z_crib.pak.xen");
        var library = Path.Combine(data, "FXFILES", "MaterialLibrary.bin.xen");
        Assert.SkipWhen(!File.Exists(package) || !File.Exists(library), "Retail Xbox 360 Lounge and material library required.");
        using var fs = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(fs);
        var archive = ArchiveAssetBackend.TryBorrowLegacy(fs);
        Assert.NotNull(archive);
        var entry = Assert.Single(archive.Entries, e => e.PakTypeHash == 0x2C3B5ADC && e.PakFullNameChecksum == 0x3F19314A);
        var scene = archive.ReadEntryBytes(entry);
        var matl = File.ReadAllBytes(library);
        var token = TestContext.Current.CancellationToken;
        var materials = ProvingGroundXenParkMaterials.Read(scene, matl, token);
        Assert.Equal(51, materials.Count);
        Assert.All(materials.Values, material => Assert.Null(material.NextGenPs3));
        var declared = materials.Values.Where(material => material.NextGenXen!.DiffuseTextureIndex.HasValue).ToArray();
        Assert.Equal(50, declared.Length);
        Assert.Equal(14, declared.Select(material => material.NextGenXen!.ShaderChecksum).Distinct().Count());
        Assert.Equal(21, declared.Select(material => material.Passes[0].TextureChecksum).Distinct().Count());
        Assert.Null(materials[0].ProvingGroundDiffuseUv);
        Assert.False(Assert.Single(materials[0].Passes).HasColor);

        var upperLayer = materials[0x15F8FB45];
        Assert.Equal(0x97ACA7E4u, upperLayer.NextGenXen!.ShaderChecksum);
        Assert.Equal(1, upperLayer.ProvingGroundDiffuseUv);
        Assert.Equal(1f, upperLayer.ProvingGroundDiffuseTiling);
        var pass = Assert.Single(upperLayer.Passes);
        Assert.Equal(0xD729D3B1u, pass.TextureChecksum);
        Assert.Equal(new Vector3(.741176486f), pass.Color);
        Assert.Equal(.791366935f, pass.ColorW);

        var tiled = materials[0x93FC0CAD];
        Assert.Equal(0, tiled.NextGenXen!.DiffuseTextureIndex);
        Assert.Equal(0, tiled.ProvingGroundDiffuseUv);
        Assert.Equal(.25f, tiled.ProvingGroundDiffuseTiling);
        Assert.Equal(0x98A70145u, Assert.Single(tiled.Passes).TextureChecksum);
        Assert.Equal(new Vector3(.380392194f, .392156899f, .396078467f), tiled.Passes[0].Color);

        // In this build the descriptor at 0x60F60 is D_3ChkBox_Pass0's m_sampPass0Diffuse.
        // Moving it off the admitted base slot must invalidate the binding in the actual export path.
        BinaryPrimitives.WriteUInt32BigEndian(matl.AsSpan(0x60F60 + 28), 7);
        Assert.Throws<InvalidDataException>(() => ProvingGroundXenParkMaterials.Read(scene, matl, token));
    }

    [CorpusFact]
    public void WarehousePropsPreserveNonzeroDiffuseSlotAndAlphaReference()
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)", "DATA");
        var package = Path.Combine(data, "COMPRESSED", "PAK", "crib_objects.pak.xen");
        var library = Path.Combine(data, "FXFILES", "MaterialLibrary.bin.xen");
        Assert.SkipWhen(!File.Exists(package) || !File.Exists(library), "Retail Xbox 360 Warehouse props and material library required.");
        using var fs = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(fs);
        var archive = ArchiveAssetBackend.TryBorrowLegacy(fs);
        Assert.NotNull(archive);
        var token = TestContext.Current.CancellationToken;
        var matl = File.ReadAllBytes(library);

        var bindings = new ProvingGroundXenMaterialLibrary(matl, token);
        var expected = new ProvingGroundDiffuseBinding(3, 1, 5, 4);
        Assert.Equal(expected, bindings.FindBase(0x6D5FCB35));
        Assert.Equal(expected, bindings.FindBase(0x9DDE0964));
        Assert.Equal(new ProvingGroundDiffuseBinding(0, 0, 2, 1), bindings.FindBase(0xC73EA4C2));

        var entry = Assert.Single(archive.Entries, item => item.PakTypeHash == 0x9BCC234D && item.PakFullNameChecksum == 0x2B960695);
        var materials = ProvingGroundXenParkMaterials.Read(archive.ReadEntryBytes(entry), matl, token);
        var layered = Assert.Single(materials.Values, material => material.NextGenXen!.ShaderChecksum == 0x9DDE0964);
        Assert.Equal(3, layered.NextGenXen!.DiffuseTextureIndex);
        Assert.Equal(1, layered.ProvingGroundDiffuseUv);
        Assert.Equal(0xDFB8B3D2u, Assert.Single(layered.Passes).TextureChecksum);
        Assert.Equal((byte)90, materials[0xA34A1082].NextGenXen!.ProvingGroundAlphaReference);

        var natasEntry = Assert.Single(archive.Entries, item => item.PakTypeHash == 0x9BCC234D && item.PakFullNameChecksum == 0xF30E2F0F);
        var natas = ProvingGroundXenParkMaterials.Read(archive.ReadEntryBytes(natasEntry), matl, token)[0xA4D25AF3];
        Assert.Equal(0, natas.ProvingGroundDiffuseUv);
        Assert.Equal(1f, natas.ProvingGroundDiffuseTiling);
        Assert.Equal(0x9B78A861u, Assert.Single(natas.Passes).TextureChecksum);
    }

    [CorpusTheory]
    [InlineData("crib_objects", 6)]
    [InlineData("rigger_pieces", 5)]
    public void ConstructionPropsRetainTypedOwnersAndTexturesInNativePreparation(string packageName, int count)
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)", "DATA");
        var package = Path.Combine(data, "COMPRESSED", "PAK", packageName + ".pak.xen");
        Assert.SkipWhen(!File.Exists(package) || !ProvingGroundXenPropSource.IsInstallPackage(package),
            "Retail Xbox 360 construction props and material library required.");
        var archive = ArchiveAssetBackend.TryOpen(package);
        Assert.NotNull(archive);
        using var owner = archive.FileSystem;
        var token = TestContext.Current.CancellationToken;

        var shapes = new Dictionary<uint, (string Name, int Triangles, int Draws)>
        {
            [0xE4F0D254] = ("Small Kicker", 174, 2),
            [0x9080B154] = ("Large Kicker", 526, 2),
            [0xDA3BE755] = ("Boost Kicker", 182, 3),
            [0x91559429] = ("Funbox", 36, 2),
            [0x4F126612] = ("Bridge Barrier", 20, 3),
            [0xEB363566] = ("Water Wood", 464, 1),
            [0xF98D6482] = ("Girder", 42, 1),
            [0xA79FC35F] = ("QP Barrier", 38, 1),
            [0xF30E2F0F] = ("PB Natas", 92, 2),
            [0x2B960695] = ("Slums Dumpster", 125, 5),
            [0xD5E27019] = ("Camera Stand", 285, 2)
        };
        var models = ProvingGroundXenPropSource.FindModels(archive, token).ToArray();
        Assert.Equal(count, models.Length);
        foreach (var model in models)
        {
            var expected = shapes[model.Entry.PakFullNameChecksum];
            var prop = ProvingGroundXenPropSource.Resolve(model, token);
            Assert.NotNull(prop);
            Assert.Equal(expected.Name, prop.Name);
            Assert.Equal(model.Entry.PakParentChecksum, prop.TextureBank.Entry.PakFullNameChecksum);
            Assert.Same(model.Backend.FileSystem, prop.TextureBank.Backend.FileSystem);
            Assert.Null(ProvingGroundXenPropSource.Resolve(prop.TextureBank, token));

            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = model,
                FileName = model.EntryName,
                OutputStem = expected.Name,
                SourceKind = ModelSourceKind.XbxScene,
                CancellationToken = token
            });
            Assert.True(Assert.IsType<XbxSceneNativeSource>(document.NativeSource).IsProvingGroundXenProp);
            Assert.Equal(expected.Triangles, document.TriangleCount);
            Assert.True(ProvingGroundXenParkSceneAdapter.TryAdaptProp(document, model.DisplayName, out var scene,
                out var reason, token), reason);
            Assert.NotNull(scene);
            var draws = scene.Meshes.SelectMany(static mesh => mesh.Primitives).ToArray();
            Assert.Equal(expected.Draws, draws.Length);
            Assert.All(draws, draw => Assert.NotNull(scene.Materials[draw.MaterialIndex!.Value].Texture));
            uint?[]? expectedImages = model.Entry.PakFullNameChecksum switch
            {
                0xF30E2F0F => [0x9B78A861u, 0xD83A846Cu],
                0x9080B154 => [0x2C953A41u, 0x6F1BA2D5u],
                0xDA3BE755 => [0x2C953A41u, 0x6F1BA2D5u, 0xDA6C8FE1u],
                0x91559429 => [0x3FF52063u, 0xDA6C8FE1u],
                _ => null
            };
            if (expectedImages is not null)
            {
                Assert.Equal(expectedImages, document.Textures.Select(static texture => texture.NativeChecksum).Order());
            }
        }
    }
}
