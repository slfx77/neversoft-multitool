// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.Presentation;
using SceneMaskEdge = Slfx77.Multitool.Core.Models.SceneMaskEdge;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3ParkImportTests(TestPaths paths)
{
    private static readonly string[] CutoutMaterialNames = ["mat_861D5712", "mat_E2962A3B", "mat_F8EF7FE6"];

    [CorpusFact]
    public void TrainingUsesOriginalStartupVisibilityAndRetainsItsDiffuseInputs()
    {
        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var package = paths.FindSampleFile(build, "z_training.pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 Training package is unavailable.");
        Assert.SkipWhen(paths.FindSampleFile(build, "qb.pak.ps3") is null, "Retail Project 8 PS3 game scripts are unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var park = P8Ps3ParkSource.TryOpen(package!, token);
        Assert.NotNull(park);
        var parser = new MeshModelParser();
        ModelDocument ReadTraining(IReadOnlyDictionary<string, bool>? visibilityOverrides) => parser.Parse(new MeshImportRequest
        {
            Source = park.Main,
            FileName = park.Main.EntryName,
            OutputStem = "z_training",
            SourceKind = ModelSourceKind.XbxScene,
            VisibilityOverrides = visibilityOverrides,
            CancellationToken = token
        });
        var document = ReadTraining(null);
        var source = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        var camera = Assert.IsType<CameraFrame>(source.OpeningParkCamera);
        Assert.InRange(Vector3.Distance(new Vector3(9.813041f, 1.428712f, 48.590755f), camera.Pose.Position),
            0f, .00001f);
        Assert.True(camera.Pose.Forward.Y < 0 && camera.Pose.Forward.Z < 0);
        var original = source.Scene;
        var draws = original.Sectors.SelectMany(sector => sector.Meshes).ToArray();
        Assert.Equal(425, draws.Length);
        Assert.Equal(6506, document.TriangleCount);
        const string tutorialMesh = "sector_D7FBF11C";
        Assert.Equal(6, document.VisibilityGroups.Count);
        Assert.Contains(document.VisibilityGroups, group => group.Id == P8Ps3TrainingScene.TutorialGroupId);
        Assert.All(document.VisibilityGroups, group => Assert.False(group.DefaultEnabled || group.IsEnabled));
        Assert.DoesNotContain(document.Meshes, mesh => mesh.Name == tutorialMesh);
        Assert.Single(original.Sectors, sector => sector.Checksum == 0xD7FBF11C);

        var withTutorial = ReadTraining(document.VisibilityGroups.ToDictionary(group => group.Id, _ => true));
        Assert.All(withTutorial.VisibilityGroups, group => Assert.True(group.IsEnabled));
        Assert.Equal(13849, withTutorial.TriangleCount);
        Assert.Single(withTutorial.Nodes, node => node.Name == tutorialMesh);
        var ramp = Assert.Single(withTutorial.Nodes, node => node.Name == "sector_B34D495A");
        Assert.InRange(Vector3.Distance(ramp.Transform.Translation, new Vector3(24.456913f, .778711f, 69.22422f)),
            0f, .00001f);
        var rotated = Assert.Single(withTutorial.Nodes, node => node.Name == "sector_F9210D01");
        Assert.InRange(Vector3.Distance(Vector3.UnitX, Vector3.TransformNormal(Vector3.UnitZ, rotated.Transform)),
            0f, .00001f);
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(withTutorial, park.Main.DisplayName, out _, out var tutorialReason,
            token), tutorialReason);
        var white = Assert.Single(original.Materials, material => material.Checksum == 0x29D52799);
        var whiteDraw = Assert.Single(draws, draw => draw.MaterialChecksum == white.Checksum);
        Assert.Equal((ushort)0, whiteDraw.P8Ps3UvDeclarations);
        Assert.True(white.P8Ps3DiffuseIsUniformWhite);
        Assert.All(whiteDraw.Vertices, vertex => Assert.Equal(Vector2.Zero, vertex.TexCoord));
        var dictionary = park.Textures.ReadBytes();
        var vram = park.TextureVram.ReadBytes();
        Assert.True(NextGenTexFile.IsPs3WhiteBc1MipChain(dictionary, vram, 0x281566A3));
        vram[0x110A27] ^= 1; // A selector in the last block of the 4×4 level.
        Assert.False(NextGenTexFile.IsPs3WhiteBc1MipChain(dictionary, vram, 0x281566A3));

        var tinted = Assert.Single(original.Materials, material => material.Checksum == 0x5AE37CE9);
        Assert.Equal(1, tinted.P8Ps3Park!.DiffuseUvSet);
        Assert.Equal(0x799E20ACu, Assert.Single(tinted.Passes).TextureChecksum);
        var uv1Draws = draws.Where(draw => draw.MaterialChecksum == tinted.Checksum).ToArray();
        Assert.Equal(7, uv1Draws.Length);
        Assert.All(uv1Draws, draw => Assert.Equal(draw.ExtraTexCoords[0], P8Ps3ParkUvs.Select(draw, tinted).Diffuse));
        var roadMaterials = original.Materials.Where(material => material.NextGenPs3?.ShaderChecksum == 0xF465AF9C).ToArray();
        Assert.NotEmpty(roadMaterials);
        Assert.All(roadMaterials, material =>
        {
            Assert.Equal(0.25f, material.P8Ps3Park!.DiffuseUvScale);
            var color = material.NextGenPs3!.PixelProperties[1];
            var pass = Assert.Single(material.Passes);
            Assert.True(pass.HasColor);
            Assert.Equal(color, new Vector4(pass.Color, pass.ColorW));
        });
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, park.Main.DisplayName, out _, out var reason, token), reason);
        AssertCollision(document, 57);
        AssertCollision(withTutorial, 120);

        void AssertCollision(ModelDocument prepared, int expectedSurfaces)
        {
            Assert.True(ConsoleHavokLevelCollision.TryPopulate(prepared, park.Main, 1f, token));
            var overlay = Assert.Single(prepared.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
            Assert.Equal(expectedSurfaces, overlay.ObjectCount);
            Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(prepared, park.Main.DisplayName, out _, out var overlayReason,
                token), overlayReason);
        }
    }

    [CorpusFact]
    public void OriginalParkSuppliesTheSameGeometryAndDiffuseImagesToPreviewAndExport()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail builds unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)");
        Assert.SkipWhen(P8Ps3ParkSource.FindPrimaryPackage(install) is null, "Project 8 PS3 park package unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var park = P8Ps3ParkSource.TryOpen(install, token);
        Assert.NotNull(park);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = park.Main,
            FileName = park.Main.EntryName,
            OutputStem = "z_cretepark",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        var native = Assert.IsType<XbxSceneNativeSource>(document.NativeSource);
        Assert.True(native.IsP8Ps3Park);
        Assert.True(document.PreserveVertexNormals);
        Assert.Equal(901, native.Scene.Sectors.Sum(static sector => sector.Meshes.Length));
        Assert.Equal(30169, native.Scene.Sectors.SelectMany(s => s.Meshes).Sum(m => m.FaceIndices.Length / 3));
        // The regular geometry writer removes zero-area and near-zero-area source triangles.
        Assert.Equal(30143, document.TriangleCount);
        Assert.True(BlendPackageManifest.FromDocument(document, "park.blend").FrameParkOnOpen);
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, park.Main.DisplayName, out var preview, out var reason, token), reason);
        Assert.Equal(document.TriangleCount, preview.Meshes.Sum(m => m.Primitives.Sum(p => p.Indices.Count / 3)));
        Assert.NotEmpty(preview.Images);
        Assert.Equal(document.Textures.Count, preview.Images.Count);
        Assert.Equal(document.Materials.Select(m => m.BaseColor), preview.Materials.Select(m => m.BaseColor));
        var cutoutIndices = Enumerable.Range(0, document.Materials.Count)
            .Where(index => document.Materials[index].AlphaMode == ModelAlphaMode.Mask).ToArray();
        Assert.Equal(CutoutMaterialNames,
            cutoutIndices.Select(index => document.Materials[index].Name).Order(StringComparer.Ordinal));
        Assert.All(cutoutIndices, index =>
        {
            var cutoff = document.Materials[index].Name switch
            {
                "mat_861D5712" => 15f / 255f, // a painted decal
                "mat_E2962A3B" => 10f / 255f,
                _ => 45f / 255f
            };
            Assert.Equal(cutoff, document.Materials[index].AlphaCutoff);
            // The preview accepts equality where the game's test does not, so it takes the next value up.
            Assert.Equal(MathF.BitIncrement(cutoff), preview.Materials[index].AlphaCutoff);
            Assert.Equal(SceneMaskEdge.Exact, preview.Materials[index].MaskEdge);
        });
        Assert.Equal(18, preview.Meshes.SelectMany(mesh => mesh.Primitives)
            .Count(primitive => primitive.MaterialIndex is { } index && cutoutIndices.Contains(index)));
        AssertPass0ColorExports(document, native);

        var material = document.Meshes.SelectMany(m => m.Primitives).Where(p => p.Indices.Length > 0)
            .Select(p => document.Materials[p.MaterialIndex]).First(m => m.TextureIndex.HasValue);
        material.TextureIndex = null;
        Assert.False(P8Ps3ParkSceneAdapter.TryAdapt(document, park.Main.DisplayName, out _, out _, token));
    }

    private static void AssertPass0ColorExports(ModelDocument document, XbxSceneNativeSource native)
    {
        // Big-endian pixel-vector words from the original Skate Park property blocks.
        var factors = new Dictionary<uint, (uint Texture, string Parameter, uint[] Words)>
        {
            [0x4DE5EDCF] = (0xB9E921DB, "m_psPass0Color", [0x3F2BABAC, 0x3F3BBBBC, 0x3F23A3A4, 0x3F3BDB2B]),
            [0x921B6699] = (0xB9E921DB, "m_psPass0Color", [0x3F41C1C3, 0x3F48C8CA, 0x3F31B1B2, 0x3F3BDB2B]),
            [0x361586F5] = (0x745DBD8E, "m_psPass0MaterialColor", [0x3F70F0F2, 0x3F63E3E5, 0x3F58D8DA, 0x3F800000])
        };
        var draws = new ModelDocument
        {
            Name = "Skate Park pass zero", SourceKind = document.SourceKind, PreserveVertexNormals = true
        };
        draws.Textures.AddRange(document.Textures);
        foreach (var (checksum, expected) in factors)
        {
            var index = Array.FindIndex(native.Scene.Materials, material => material.Checksum == checksum);
            Assert.True(index >= 0);
            var material = document.Materials[index];
            Assert.Equal(ModelAlphaMode.Opaque, material.AlphaMode);
            Assert.Equal(expected.Texture, document.Textures[material.TextureIndex!.Value].NativeChecksum);
            var color = material.BaseColor;
            Assert.Equal(expected.Words, new[] { color.X, color.Y, color.Z, color.W }.Select(BitConverter.SingleToUInt32Bits));

            // Serialize one original draw for each source material; the rest of the park is irrelevant here.
            var primitive = document.Meshes.SelectMany(mesh => mesh.Primitives).First(p => p.MaterialIndex == index);
            var mesh = new ModelMesh { Name = primitive.Name };
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = primitive.Name, Indices = primitive.Indices, Vertices = primitive.Vertices,
                MaterialIndex = draws.Materials.Count
            });
            draws.Materials.Add(material);
            draws.Nodes.Add(new ModelNode { Name = mesh.Name, MeshIndex = draws.Meshes.Count });
            draws.Meshes.Add(mesh);
        }

        var blend = BlendPackageManifest.FromDocument(draws, "park.blend");
        foreach (var material in blend.Materials)
        {
            var source = Assert.Single(material.NativeMetadata);
            Assert.True(Assert.IsType<bool>(source["pass0ColorProjected"]));
            var expected = factors[Assert.IsType<uint>(source["checksum"])];
            Assert.Equal(expected.Parameter, Assert.IsType<string>(source["pass0ColorParameter"]));
            Assert.Equal(expected.Words, material.BaseColor.Select(BitConverter.SingleToUInt32Bits));
        }

        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(draws);
        Assert.NotNull(bytes);
        using var glb = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
        var materials = glb.RootElement.GetProperty("materials").EnumerateArray().ToArray();
        Assert.Equal(factors.Count, materials.Length);
        foreach (var material in materials)
        {
            var source = material.GetProperty("extras").GetProperty("neversoftP8Ps3ParkMaterial");
            var checksum = source.GetProperty("checksum").GetUInt32();
            var factor = material.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor").EnumerateArray();
            Assert.Equal(factors[checksum].Words, factor.Select(channel => BitConverter.SingleToUInt32Bits(channel.GetSingle())));
        }
    }
}
