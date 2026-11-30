// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ProvingGroundPs3SkinLayerTests(TestPaths paths)
{
    [CorpusFact]
    public void DirectBlenderPackageKeepsTonysThreeTorsoLayersAndOriginalDiffuse()
    {
        var data = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA");
        var model = Path.Combine(data, "MODELS", "SKATER_PRO", "PRO_HAWK");
        var skin = model + ".SKIN.PS3";
        var globalPak = Path.Combine(data, "PAK", "GLOBAL_PED_TEX.PAK.PS3");
        var globalVram = Path.Combine(data, "PAK", "GLOBAL_PED_TEX_VRAM.PAK.PS3");
        string[] fixtures = [skin, model + ".SKIV.PS3", model + ".TEX.PS3", model + ".TVX.PS3", globalPak, globalVram];
        Assert.SkipWhen(fixtures.Any(path => !File.Exists(path)), "Retail Tony PS3 skin and texture banks unavailable.");

        var local = NextGenTexFile.Parse(File.ReadAllBytes(model + ".TEX.PS3"), File.ReadAllBytes(model + ".TVX.PS3"));
        Assert.True(local.Success, local.ErrorMessage);
        var global = ReadPedestrianBank(globalPak, globalVram);
        const uint diffuse = 0xFD99221E;
        const uint pass3 = 0x38325D62;
        Assert.DoesNotContain(local.Textures, t => t.Checksum is diffuse or pass3);

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(skin), FileName = Path.GetFileName(skin), OutputStem = "PRO_HAWK",
            SourceKind = ModelSourceKind.XbxScene, CancellationToken = TestContext.Current.CancellationToken
        });
        var scene = Assert.IsType<XbxSceneNativeSource>(document.NativeSource).Scene;
        var torso = Array.FindIndex(scene.Materials, material => material.Checksum == 0x15AA8666);
        Assert.InRange(torso, 0, document.Materials.Count - 1);
        Assert.Equal(864, document.Meshes.SelectMany(m => m.Primitives)
            .Where(p => p.MaterialIndex == torso).Sum(p => p.Indices.Length / 3));

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "PRO_HAWK.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestInput = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestInput);
        var materials = manifest.RootElement.GetProperty("Materials");
        Assert.Single(materials.EnumerateArray(), m => m.TryGetProperty("ProvingGroundSkinLayers", out _));
        var material = materials[torso];
        var active = manifest.RootElement.GetProperty("Textures")[material.GetProperty("TextureIndex").GetInt32()];
        Assert.Equal(diffuse, active.GetProperty("NativeChecksum").GetUInt32());
        var sourceDiffuse = Assert.Single(global.Textures, t => t.Checksum == diffuse);
        using var rgba = archive.GetEntry(active.GetProperty("RgbaPath").GetString()!)!.Open();
        using var pixels = new MemoryStream();
        rgba.CopyTo(pixels);
        Assert.Equal(sourceDiffuse.Pixels, pixels.ToArray());

        var layers = material.GetProperty("ProvingGroundSkinLayers");
        Assert.Equal("15AA8666", layers.GetProperty("MaterialChecksum").GetString());
        var samplers = layers.GetProperty("Samplers").EnumerateArray().ToArray();
        Assert.Equal(3, samplers.Length);
        CheckSampler("m_sampPass1Diffuse", 3, 3, 0x10A0EDE3, 128, local);
        CheckSampler("m_sampPass2Diffuse", 4, 4, 0x97AA95C5, 64, local);
        CheckSampler("m_sampPass3Diffuse", 5, 0, pass3, 64, global);

        void CheckSampler(string name, int unit, int uv, uint checksum, int size, Ps2TexResult bank)
        {
            var sampler = Assert.Single(samplers, s => s.GetProperty("Name").GetString() == name);
            Assert.Equal(unit, sampler.GetProperty("TextureUnit").GetInt32());
            Assert.Equal(uv, sampler.GetProperty("UvInput").GetInt32());
            Assert.Equal(checksum.ToString("X8"), sampler.GetProperty("Checksum").GetString());
            var source = Assert.Single(bank.Textures, t => t.Checksum == checksum);
            using var entry = archive.GetEntry(sampler.GetProperty("PngPath").GetString()!)!.Open();
            using var png = new MemoryStream();
            entry.CopyTo(png);
            png.Position = 0;
            var image = ImageFrameDecoder.DecodeFirstFrame(png, "PNG", validateCompleteImage: true, skipMetadata: false);
            Assert.Equal((size, size), (image.Width, image.Height));
            Assert.Equal(source.Pixels, image.Pixels.ToArray());
        }
    }

    private static Ps2TexResult ReadPedestrianBank(string mainPath, string vramPath)
    {
        using var main = ArchiveFileSystem.TryOpen(mainPath);
        using var vram = ArchiveFileSystem.TryOpen(vramPath);
        Assert.NotNull(main);
        Assert.NotNull(vram);
        var dictionary = Assert.Single(main.Entries, e => !e.InCompanion && e.PakFullNameChecksum == 0x144B04AD);
        var pixels = Assert.Single(vram.Entries, e => !e.InCompanion && e.PakFullNameChecksum == 0x75A4453F);
        Assert.Equal(dictionary.PakFullNameChecksum, pixels.PakParentChecksum);
        var textures = NextGenTexFile.Parse(main.ReadEntry(dictionary), vram.ReadEntry(pixels));
        Assert.True(textures.Success, textures.ErrorMessage);
        return textures;
    }
}
