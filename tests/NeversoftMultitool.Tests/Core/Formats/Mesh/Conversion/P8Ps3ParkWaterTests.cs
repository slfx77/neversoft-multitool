// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3ParkWaterTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("z_cartoon", "Water", "04CCEB25", 13, false, 9, 0x050D80)]
    [InlineData("z_funpark", "WaterCubeRefractionInteractive", "31DD1AE0", 15, true, 7, 0x071D80)]
    public void DirectBlendPackageRetainsOwnedWaterTexturesAndControls(string zone, string template, string shader,
        int parameterCount, bool requiresRipple, int drawCount, int cubeOffset)
    {
        var package = paths.FindSampleFile("Tony Hawk's Project 8 (2006-10-6, PS3 - Final)", zone + ".pak.ps3");
        Assert.SkipWhen(package is null, "Retail Project 8 PS3 water package is unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var park = P8Ps3ParkSource.TryOpen(package!, token);
        Assert.NotNull(park);
        var original = Project8Ps3ParkSceneFile.Parse(park.Main.ReadBytes(), park.GeometryVram.ReadBytes(), token);
        var textures = park.LoadTextures(original, token).Diffuse;
        var water = original.Materials.Where(material => P8Ps3WaterInputs.From(material) is not null)
            .ToDictionary(material => material.Checksum);
        var draws = original.Sectors.SelectMany(sector => sector.Meshes)
            .Where(draw => water.ContainsKey(draw.MaterialChecksum)).ToArray();
        Assert.Equal(drawCount, draws.Length);

        var selected = water[0x9056FB00];
        var cube = Assert.IsType<Ps3Bc1Cubemap>(selected.Ps3WaterReflection);
        Assert.Equal(0x02360408u, cube.Checksum);
        Assert.Equal(64, cube.Size);
        var vram = park.TextureVram.ReadBytes();
        for (var face = 0; face < 6; face++)
        {
            Assert.True(cube.GetFace(face).Span.SequenceEqual(vram.AsSpan(cubeOffset + face * 0xB00, 0x800)));
        }
        vram[cubeOffset + 0xAA8] ^= 1;
        Assert.Null(NextGenTexFile.ReadPs3Bc1Cubemap(park.Textures.ReadBytes(), vram, cube.Checksum));

        var sampled = Assert.Single(draws, draw => draw.MaterialChecksum == selected.Checksum);
        var subset = new ParsedXbxScene
        {
            Materials = [selected],
            Sectors = [new XbxSector { BoneIndex = -1, Meshes = [sampled] }],
            Links = []
        };
        var document = ModelDocument.CreateNative("Water inputs", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(subset, textures) { IsP8Ps3Park = true });
        MeshModelParser.AppendXbxMaterials(document, subset);
        XbxGeometryWriter.PopulateXbxScene(document, subset, textures);
        using var payload = new MemoryStream();
        BlendPackageWriter.Write(document, payload, zone + ".blend", token);
        payload.Position = 0;
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var entry = manifest.RootElement.GetProperty("Materials")[0].GetProperty("P8Ps3Water");
        Assert.Equal(template, entry.GetProperty("Template").GetString());
        Assert.Equal(shader, entry.GetProperty("ShaderChecksum").GetString());
        Assert.Equal(requiresRipple, entry.GetProperty("RequiresRippleTexture").GetBoolean());
        if (requiresRipple)
        {
            Assert.False(entry.TryGetProperty("InspectionBasis", out _));
        }
        else
        {
            var basis = entry.GetProperty("InspectionBasis");
            Assert.Equal([0f, 1f, 0f], basis.GetProperty("Normal").EnumerateArray().Select(v => v.GetSingle()));
            Assert.Equal([0f, 0f, 1f], basis.GetProperty("Binormal").EnumerateArray().Select(v => v.GetSingle()));
        }
        var parameters = entry.GetProperty("Parameters");
        Assert.Equal(parameterCount, parameters.EnumerateObject().Count());
        Assert.Equal(4, parameters.GetProperty("m_Velocity1").GetArrayLength());
        Assert.Equal(requiresRipple, parameters.TryGetProperty("RippleHeight", out _));
        var samplers = entry.GetProperty("Samplers").EnumerateArray().ToArray();
        Assert.Equal([1, 2, 0, 3, 3, 3, 3, 3, 3], samplers.Select(sampler => sampler.GetProperty("TextureUnit").GetInt32()));
        Assert.Equal(["+X", "-X", "+Y", "-Y", "+Z", "-Z"], samplers.Skip(3).Select(
            sampler => sampler.GetProperty("Face").GetString()));
        Assert.All(samplers, sampler =>
            Assert.NotNull(archive.GetEntry(sampler.GetProperty("PngPath").GetString()!)));
    }
}
