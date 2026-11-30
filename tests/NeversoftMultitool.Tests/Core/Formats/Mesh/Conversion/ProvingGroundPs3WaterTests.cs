// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NativeScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using Sampler = NeversoftMultitool.Core.Formats.Mesh.XbxScene.ProvingGroundPs3WaterInputs.Sampler;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ProvingGroundPs3WaterTests(TestPaths paths)
{
    internal static void VerifyDirectBlenderPackage(ModelDocument original)
    {
        var material = Assert.Single(original.Materials, m => m.ProvingGroundWater is not null);
        var index = original.Materials.IndexOf(material);
        var draw = original.Meshes.SelectMany(m => m.Primitives).First(p => p.MaterialIndex == index);
        var part = new ModelDocument { Name = original.Name, SourceKind = original.SourceKind };
        part.Materials.Add(material);
        var mesh = new ModelMesh { Name = draw.Name };
        mesh.Primitives.Add(new ModelPrimitive { Name = draw.Name, MaterialIndex = 0, Vertices = draw.Vertices, Indices = draw.Indices });
        part.Meshes.Add(mesh);
        part.Nodes.Add(new ModelNode { Name = draw.Name, MeshIndex = 0 });
        using var data = new MemoryStream();
        BlendPackageWriter.Write(part, data, "BW Bridge.blend");
        data.Position = 0;
        using var zip = new ZipArchive(data, ZipArchiveMode.Read);
        using var jsonStream = zip.GetEntry("manifest.json")!.Open();
        using var json = JsonDocument.Parse(jsonStream);
        var blendMaterial = json.RootElement.GetProperty("Materials")[0];
        Assert.False(blendMaterial.TryGetProperty("TextureIndex", out _));
        var water = blendMaterial.GetProperty("ProvingGroundWater");
        Assert.Equal("84AF582C", water.GetProperty("MaterialChecksum").GetString());
        Assert.Equal(15, water.GetProperty("Parameters").EnumerateObject().Count());
        var samplers = water.GetProperty("Samplers").EnumerateArray().ToArray();
        Assert.Equal(9, samplers.Length);
        Assert.Equal(samplers[1].GetProperty("PngPath").GetString(), samplers[2].GetProperty("PngPath").GetString());
        Assert.Equal(new[] { "+X", "-X", "+Y", "-Y", "+Z", "-Z" }, samplers.Skip(3).Select(s => s.GetProperty("Face").GetString()).ToArray());
        var paths = samplers.Select(s => s.GetProperty("PngPath").GetString()).Distinct().ToArray();
        Assert.Equal(8, paths.Length);
        Assert.All(paths, path => Assert.True(zip.GetEntry(path!)?.Length > 0));
    }

    [CorpusFact]
    public void InteractiveWaterKeepsSourceSamplersAndResolvesItsEnvironmentBankWithoutADiffuseDraw()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)");
        var file = ProvingGroundPs3ParkSource.FindPackages(root)
            .SingleOrDefault(p => Path.GetFileName(p).Equals("z_bw_bridge.pak.ps3", StringComparison.OrdinalIgnoreCase));
        Assert.SkipWhen(file is null, "Retail Proving Ground BW Bridge is unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var park = ProvingGroundPs3ParkSource.TryOpen(file!, token);
        Assert.NotNull(park);
        var scene = park.Parse(park.Main.ReadBytes(), token);
        var material = Assert.Single(scene.Materials, m => m.Checksum == 0x84AF582C);
        Assert.Contains(scene.Sectors.SelectMany(s => s.Meshes), m => m.MaterialChecksum == material.Checksum);
        var water = Assert.IsType<ProvingGroundPs3WaterInputs>(material.NextGenPs3?.ProvingGroundWater);
        Assert.Equal(new Sampler(0x9FDAC991, 1), water.WaterNormal);
        Assert.Equal(new Sampler(0x9FDAC991, 2), water.NoisyNormal);
        Assert.Equal(new Sampler(0xFD99221E, 0), water.LerpMap);
        Assert.Equal(new Sampler(0xF85AE576, 3), water.EnvironmentCube);
        Assert.Equal(new Vector4(0.01f, -0.05f, 0f, 0f), water.Velocity1);
        Assert.Equal(new Vector4(0.1f, 0.1f, 0f, 0f), water.Velocity2);
        Assert.Equal((0.25f, 0.3f, 0.9f, 2.5f, 1.33f),
            (water.NormalBumpiness1, water.NormalBumpiness2, water.WaterAlpha, water.FresnelPower, water.IndexOfRefraction));
        Assert.Null(material.NextGenPs3!.DiffuseTextureIndex);
        Assert.Equal(0u, Assert.Single(material.Passes).TextureChecksum);

        var isolated = new NativeScene { Materials = [material], Sectors = [], Links = [] };
        var resolve = ProvingGroundPs3GlobalTextures.WithGlobals(park.Main, isolated, null, true, token);
        var png = Assert.IsType<byte[]>(resolve?.Invoke(water.LerpMap.Checksum));
        Assert.Equal((32, 32), (BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)),
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20))));
    }
}
