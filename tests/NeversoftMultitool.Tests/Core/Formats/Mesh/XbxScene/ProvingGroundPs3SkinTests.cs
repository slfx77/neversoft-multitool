using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Models;
using NativeScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class ProvingGroundPs3SkinTests(TestPaths paths)
{
    private string Tony(string extension) => Path.Combine(paths.SampleBuildsDir ?? "",
        "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)", "PS3_GAME", "USRDIR", "DATA",
        "MODELS", "SKATER_PRO", $"PRO_HAWK.{extension}.PS3");

    [CorpusFact]
    public void OriginalTonyMatchesEveryMaterialAndOrientedTriangleCornerInXbox360Release()
    {
        var skin = Tony("SKIN");
        var vram = Tony("SKIV");
        var xen = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)",
            "DATA", "COMPRESSED", "PAK", "cas_pros.pak", "PRO_HAWK.SKIN.XEN");
        Assert.SkipWhen(!File.Exists(skin) || !File.Exists(vram) || !File.Exists(xen), "Retail Tony fixtures unavailable");
        var source = new FileSystemAssetSource(skin);
        var route = NextGenSceneAssetRouter.Parse(Path.GetFileName(skin), source.ReadBytes(), source);
        Assert.True(route.IsExactLaterPs3Skin);
        Assert.Equal("PS3 (Proving Ground)", route.DisplayFormat);
        Assert.Equal(XbxNativeSkinProfile.ProvingGroundPs3, route.Scene.NativeSkinProfile);
        Assert.Equal(13, route.Scene.Materials.Length);
        Assert.Equal(6297, route.Scene.TotalTriangles);
        var hair = Assert.Single(route.Scene.Materials, material => material.Checksum == 0x85C7E962);
        Assert.Equal(0x24DB824Cu, hair.Passes[0].TextureChecksum);
        Assert.Equal(0x6F3F03F3u, hair.NextGenPs3!.ShaderChecksum);
        var textures = NextGenSkinTextures.FromPs3Skin(source, source.EntryName);
        Assert.NotNull(textures);
        Assert.NotEmpty(textures(hair.Passes[0].TextureChecksum)!);
        var xbox = NextGenSceneFile.ParseLaterXenSkin(Path.GetFileName(xen), File.ReadAllBytes(xen));
        // XbxVertex value equality includes normal, UV, color, palette slots and weights.
        // Shared corner IDs keep exact seams and distinguish reversed winding.
        var corners = new Dictionary<XbxVertex, int>();
        var expected = ReadTriangles(xbox, corners);
        var actual = ReadTriangles(route.Scene, corners);
        Assert.Equal(expected.OrderBy(pair => pair.Key), actual.OrderBy(pair => pair.Key));
    }

    [CorpusFact]
    public void NormalModelImportBindsGlobalTexturesAndPreservesEachOfTonysHairCoverageStates()
    {
        var skin = Tony("SKIN");
        Assert.SkipWhen(!File.Exists(skin), "Retail Tony PS3 skin unavailable");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(skin), FileName = Path.GetFileName(skin), OutputStem = "PRO_HAWK",
            SourceKind = ModelSourceKind.XbxScene, CancellationToken = TestContext.Current.CancellationToken
        });
        Assert.Equal(13, document.Materials.Count);
        Assert.All(document.Materials, material => Assert.NotNull(material.TextureIndex));
        Assert.Contains(document.Textures, image => image.NativeChecksum == 0x5595E0E1 && image.PngBytes?.Length > 0);
        Assert.Contains(document.Textures, image => image.NativeChecksum == 0xFD99221E && image.PngBytes?.Length > 0);
        var scene = Assert.IsType<XbxSceneNativeSource>(document.NativeSource).Scene;
        Assert.True(P8SkinSceneAdapter.TryAdapt(document, skin, out var preview, out var reason,
            TestContext.Current.CancellationToken), reason);
        var projected = new[] { (0x1CCEB8D8u, ModelAlphaMode.Mask, (byte)1), (0x85C7E962u, ModelAlphaMode.Blend, (byte)25) };
        foreach (var (checksum, expectedMode, threshold) in projected)
        {
            var index = Array.FindIndex(scene.Materials, source => source.Checksum == checksum);
            Assert.InRange(index, 0, scene.Materials.Length - 1);
            var material = document.Materials[index];
            var alpha = Assert.Single(material.NativeMetadata.OfType<NextGenSkinAlphaMetadata>());
            Assert.Equal("pg_ps3_hair_alpha", alpha.Kind);
            Assert.Equal(threshold, alpha.CutoffByte);
            Assert.Equal(1f, alpha.OriginalDiffuseAlpha);
            Assert.True(alpha.AlphaTestEnabled);
            Assert.True(material.DoubleSided);
            Assert.Equal(expectedMode, material.AlphaMode);
            Assert.Equal(scene.Materials[index].Passes[0].ColorW, material.BaseColor.W);
            var prepared = preview.Materials[index];
            var raw = threshold / 255f;
            Assert.Equal(raw, material.AlphaCutoff);
            Assert.Equal(MathF.BitIncrement(raw), prepared.AlphaCutoff);
            Assert.True(raw < prepared.AlphaCutoff);
            Assert.Equal((SceneAlphaMode)expectedMode, prepared.AlphaMode);
            Assert.Equal(expectedMode == ModelAlphaMode.Mask ? SceneMaskEdge.Exact : SceneMaskEdge.Smoothed, prepared.MaskEdge);
            Assert.Equal(expectedMode == ModelAlphaMode.Blend ? prepared.AlphaCutoff : (float?)null, prepared.BlendAlphaCutoff);
            var sourceState = NativeRenderMetadataJson.ToDictionary(alpha);
            Assert.Equal("greater", sourceState["alphaComparison"]);
            Assert.Equal("less_equal", sourceState["depthCompare"]);
            Assert.True(Assert.IsType<bool>(sourceState["depthWrite"]));
            Assert.All(document.Meshes.SelectMany(m => m.Primitives).Where(p => p.MaterialIndex == index)
                .SelectMany(p => p.Vertices), vertex => Assert.Equal(1f, vertex.Color.W));
        }
        Assert.Equal(2, document.Materials.Count(m => m.NativeMetadata.OfType<NextGenSkinAlphaMetadata>().Any()));
    }

    [CorpusFact]
    public void RejectsDuplicateAndOutOfRangeDestinationSlots()
    {
        var skin = Tony("SKIN");
        var vram = Tony("SKIV");
        Assert.SkipWhen(!File.Exists(skin) || !File.Exists(vram), "Retail Tony PS3 fixtures unavailable");
        var data = File.ReadAllBytes(skin);
        var graphics = File.ReadAllBytes(vram);
        var descriptor = NextGenSceneBinary.FindDescriptors(data).Min();
        var first = descriptor + NextGenSceneBinary.LongBufferDescriptorSize + 0x1C;
        // The first retail batch has at least two vertices. Reusing its first slot would discard one.
        Assert.True(NextGenSceneBinary.ReadUInt32(data, descriptor + 0x30) >= 2);
        var firstSlot = NextGenSceneBinary.ReadUInt16(data, first);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(first + NextGenSceneBinary.VertexStride), firstSlot);
        Assert.Throws<InvalidDataException>(() => NextGenSceneFile.ParseLaterPs3Skin(Path.GetFileName(skin), data, graphics));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(first), ushort.MaxValue);
        Assert.Throws<InvalidDataException>(() => NextGenSceneFile.ParseLaterPs3Skin(Path.GetFileName(skin), data, graphics));
    }

    private static Dictionary<(uint Material, int A, int B, int C), int> ReadTriangles(
        NativeScene scene, Dictionary<XbxVertex, int> corners)
    {
        var result = new Dictionary<(uint, int, int, int), int>();
        foreach (var mesh in scene.Sectors.SelectMany(sector => sector.Meshes))
        {
            var ids = new int[mesh.Vertices.Length];
            for (var i = 0; i < ids.Length; i++)
            {
                var vertex = mesh.Vertices[i];
                if (!corners.TryGetValue(vertex, out var id))
                {
                    id = corners.Count;
                    corners.Add(vertex, id);
                }
                ids[i] = id;
            }
            for (var i = 0; i < mesh.FaceIndices.Length; i += 3)
            {
                var a = ids[mesh.FaceIndices[i]];
                var b = ids[mesh.FaceIndices[i + 1]];
                var c = ids[mesh.FaceIndices[i + 2]];
                var triangle = (a,b,c);
                if ((b,c,a).CompareTo(triangle) < 0) triangle = (b,c,a);
                if ((c,a,b).CompareTo(triangle) < 0) triangle = (c,a,b);
                var key = (mesh.MaterialChecksum, triangle.Item1, triangle.Item2, triangle.Item3);
                result[key] = result.GetValueOrDefault(key) + 1;
            }
        }
        return result;
    }
}
