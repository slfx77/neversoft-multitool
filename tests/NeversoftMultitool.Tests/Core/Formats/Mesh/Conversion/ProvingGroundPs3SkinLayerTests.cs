// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ProvingGroundPs3SkinLayerTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailTorsoRetainsOriginalPackedPairsWithoutChangingDiffuseProjection()
    {
        var data = RetailDataDirectory();
        var model = Path.Combine(data, "MODELS", "SKATER_PRO", "PRO_HAWK");
        var skiv = model + ".SKIV.PS3";
        string[] fixtures = [model + ".SKIN.PS3", skiv, model + ".TEX.PS3", model + ".TVX.PS3",
            Path.Combine(data, "PAK", "GLOBAL_PED_TEX.PAK.PS3"),
            Path.Combine(data, "PAK", "GLOBAL_PED_TEX_VRAM.PAK.PS3")];
        Assert.SkipWhen(fixtures.Any(path => !File.Exists(path)), "Retail Tony PS3 skin and texture banks unavailable.");

        var skin = fixtures[0];
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(skin),
            FileName = Path.GetFileName(skin),
            OutputStem = "PRO_HAWK",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = token
        });
        const uint torsoChecksum = 0x15AA8666;
        var scene = Assert.IsType<XbxSceneNativeSource>(document.NativeSource).Scene;
        var source = Assert.Single(scene.Sectors.SelectMany(sector => sector.Meshes), mesh => mesh.MaterialChecksum == torsoChecksum);
        Assert.True(source.IsPreTriangulated);
        ushort[] firstCorners = [0, 1, 2, 1, 3, 2, 4, 5, 6];
        Assert.Equal(firstCorners, source.FaceIndices.AsSpan(0, firstCorners.Length).ToArray());
        var raw = source.ProvingGroundPs3SkinAttributes;
        Assert.NotNull(raw);
        Assert.Equal(source.Vertices.Length, raw.VertexCount);

        var torso = Array.FindIndex(scene.Materials, material => material.Checksum == torsoChecksum);
        var primitive = Assert.Single(document.Meshes.SelectMany(mesh => mesh.Primitives), p => p.MaterialIndex == torso);
        Assert.Equal(source.FaceIndices.Length, primitive.Indices.Length);
        Assert.True(P8SkinSceneAdapter.TryAdapt(document, skin, out var preview, out var reason, token), reason);
        Assert.NotNull(preview);
        var diffuse = Assert.Single(preview.Meshes.SelectMany(mesh => mesh.Primitives), p => p.MaterialIndex == torso);
        Assert.Empty(diffuse.Attributes);

        const int torsoAttributeStart = 0xBB00;
        const int sourceStride = 0x18;
        const int pairSize = 2 * sizeof(ushort);
        int[] offsets = [0x04, 0x08, 0x0C, 0x10, 0x14];
        var packed = File.ReadAllBytes(skiv);
        Assert.Equal(offsets.Length, primitive.NativeVertexAttributes.Count);
        Span<byte> savedPair = stackalloc byte[pairSize];
        for (var lane = 0; lane < offsets.Length; lane++)
        {
            var offset = offsets[lane];
            var stream = Assert.Single(primitive.NativeVertexAttributes, a => a.Name == $"pg-ps3-skin-attribute-{offset:X2}");
            Assert.Equal($"neversoft.pg.ps3.skin.attribute-{offset:X2}", stream.Semantic);
            Assert.Equal(SceneAttributeDomain.Vertex, stream.Domain);
            Assert.Equal(SceneAttributeComponentType.UInt16, stream.ComponentType);
            Assert.Equal(2, stream.Components);
            Assert.Equal(pairSize, stream.ByteStride);
            Assert.Equal(primitive.Vertices.Length, stream.Count);
            Assert.False(stream.Normalized);
            for (var corner = 0; corner < firstCorners.Length; corner++)
            {
                var sourceIndex = firstCorners[corner];
                var original = packed.AsSpan(torsoAttributeStart + sourceIndex * sourceStride + offset, pairSize);
                var u = BinaryPrimitives.ReadUInt16BigEndian(original);
                var v = BinaryPrimitives.ReadUInt16BigEndian(original[sizeof(ushort)..]);
                var sourcePair = raw.GetVertexBits(sourceIndex).Slice(lane * 2, 2);
                Assert.Equal((u, v), (sourcePair[0], sourcePair[1]));
                stream.CopyContentTo(primitive.Indices[corner] * pairSize, savedPair);
                Assert.Equal((u, v), (BinaryPrimitives.ReadUInt16LittleEndian(savedPair),
                    BinaryPrimitives.ReadUInt16LittleEndian(savedPair[sizeof(ushort)..])));
                if (lane == 0)
                {
                    var expectedUv = new Vector2((float)BitConverter.UInt16BitsToHalf(u), 1f - (float)BitConverter.UInt16BitsToHalf(v));
                    Assert.Equal(expectedUv, diffuse.Vertices[diffuse.Indices[corner]].TexCoord);
                }
            }
        }
    }

    [CorpusFact]
    public void DirectBlenderPackageKeepsTonysTorsoLayersOriginalDiffuseAndPhysicalAttributes()
    {
        var data = RetailDataDirectory();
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
        var primitive = Assert.Single(document.Meshes.SelectMany(m => m.Primitives), p => p.MaterialIndex == torso);
        Assert.Equal(864, primitive.Indices.Length / 3);

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "PRO_HAWK.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestInput = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestInput);
        var savedPrimitive = Assert.Single(manifest.RootElement.GetProperty("Meshes").EnumerateArray()
            .SelectMany(m => m.GetProperty("Primitives").EnumerateArray()),
            p => p.GetProperty("MaterialIndex").GetInt32() == torso);
        var attributeBuffers = savedPrimitive.GetProperty("ProvingGroundSkinAttributes").EnumerateArray().ToArray();
        Assert.Equal(5, attributeBuffers.Length);
        for (var lane = 0; lane < attributeBuffers.Length; lane++)
        {
            var attribute = primitive.NativeVertexAttributes[lane];
            var buffer = attributeBuffers[lane];
            Assert.Equal(attribute.Name, buffer.GetProperty("Name").GetString());
            using var stored = archive.GetEntry(buffer.GetProperty("Path").GetString()!)!.Open();
            using var bytes = new MemoryStream();
            stored.CopyTo(bytes);
            Assert.Equal(attribute.CopyContent(), bytes.ToArray());
        }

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
        Assert.Equal(15f, layers.GetProperty("Pass3Tiling").GetSingle());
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

    private string RetailDataDirectory() => Path.Combine(paths.SampleBuildsDir ?? "",
        "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)", "PS3_GAME", "USRDIR", "DATA");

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
