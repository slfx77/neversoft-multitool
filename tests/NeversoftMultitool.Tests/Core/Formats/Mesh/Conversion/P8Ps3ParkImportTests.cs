// SPDX-License-Identifier: 0BSD
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SceneMaskEdge = Slfx77.Multitool.Core.Models.SceneMaskEdge;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3ParkImportTests(TestPaths paths)
{
    private static readonly string[] CutoutMaterialNames = ["mat_E2962A3B", "mat_F8EF7FE6"];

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
            var cutoff = document.Materials[index].Name == "mat_E2962A3B" ? 10f / 255f : 45f / 255f;
            Assert.Equal(cutoff, document.Materials[index].AlphaCutoff);
            Assert.Equal(cutoff, preview.Materials[index].AlphaCutoff);
            Assert.Equal(SceneMaskEdge.Exact, preview.Materials[index].MaskEdge);
        });
        Assert.Equal(16, preview.Meshes.SelectMany(mesh => mesh.Primitives)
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
