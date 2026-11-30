// SPDX-License-Identifier: 0BSD
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3ParkImportTests(TestPaths paths)
{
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
        AssertPass0ColorExports(document, native);

        var material = document.Meshes.SelectMany(m => m.Primitives).Where(p => p.Indices.Length > 0)
            .Select(p => document.Materials[p.MaterialIndex]).First(m => m.TextureIndex.HasValue);
        material.TextureIndex = null;
        Assert.False(P8Ps3ParkSceneAdapter.TryAdapt(document, park.Main.DisplayName, out _, out _, token));
    }

    private static void AssertPass0ColorExports(ModelDocument document, XbxSceneNativeSource native)
    {
        // Big-endian m_psPass0Color words in the two original records sharing the same diffuse image.
        var factors = new Dictionary<uint, uint[]>
        {
            [0x4DE5EDCF] = [0x3F2BABAC, 0x3F3BBBBC, 0x3F23A3A4, 0x3F3BDB2B],
            [0x921B6699] = [0x3F41C1C3, 0x3F48C8CA, 0x3F31B1B2, 0x3F3BDB2B]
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
            Assert.Equal(0xB9E921DBu, document.Textures[material.TextureIndex!.Value].NativeChecksum);
            var color = material.BaseColor;
            Assert.Equal(expected, new[] { color.X, color.Y, color.Z, color.W }.Select(BitConverter.SingleToUInt32Bits));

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
            Assert.Equal(factors[Assert.IsType<uint>(source["checksum"])], material.BaseColor.Select(BitConverter.SingleToUInt32Bits));
        }

        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(draws);
        Assert.NotNull(bytes);
        using var glb = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes, 12)));
        var materials = glb.RootElement.GetProperty("materials").EnumerateArray().ToArray();
        Assert.Equal(2, materials.Length);
        foreach (var material in materials)
        {
            var source = material.GetProperty("extras").GetProperty("neversoftP8Ps3ParkMaterial");
            var checksum = source.GetProperty("checksum").GetUInt32();
            var factor = material.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor").EnumerateArray();
            Assert.Equal(factors[checksum], factor.Select(channel => BitConverter.SingleToUInt32Bits(channel.GetSingle())));
        }
    }
}
