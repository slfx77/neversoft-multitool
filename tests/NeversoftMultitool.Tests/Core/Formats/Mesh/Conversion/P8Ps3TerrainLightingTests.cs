// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3TerrainLightingTests(TestPaths paths)
{
    [CorpusFact]
    public void SkateShopBlendPackageRetainsOriginalTerrainSamplersAndNamedCornerUvs()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Retail builds unavailable.");
        var zones = Path.Combine(paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)",
            "PS3_GAME", "USRDIR", "DATA", "ZONES");
        var primary = Path.Combine(zones, "z_skateshop.pak.ps3");
        Assert.SkipWhen(!File.Exists(primary) || !File.Exists(Path.Combine(zones, "z_skateshop_vram.pak.ps3")),
            "The original Project 8 PS3 Skate Shop package pair is unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var park = P8Ps3ParkSource.TryOpen(primary, token);
        Assert.NotNull(park);
        var original = Project8Ps3ParkSceneFile.Parse(park.Main.ReadBytes(), park.GeometryVram.ReadBytes(), token);
        var textures = NextGenSkinTextures.FromPark(park, token);

        // Keep three original eligible draws for all four images and one original zero-shadow draw.
        var cases = new (uint Material, uint Ambient, uint Shadow)[]
        {
            (0x13DE5128, 0x778B446B, 0x176BD3E9),
            (0x046FAC7C, 0x778B446B, 0x176BD3E9),
            (0xCD1959C6, 0xFE130E45, 0x281566A3),
            (0x8D70CD89, 0xFE130E45, 0)
        };
        var originalDraws = original.Sectors.SelectMany(static sector => sector.Meshes).ToArray();
        var interior = original.Materials.Where(static material =>
            material.NextGenPs3 is { ShaderChecksum: 0x961C0A84, RenderState: [15, ..] })
            .Select(static material => material.Checksum).ToHashSet();
        Assert.Equal(652, originalDraws.Count(draw => interior.Contains(draw.MaterialChecksum)));
        Assert.Equal(10, originalDraws.Count(draw => draw.MaterialChecksum == 0x8D70CD89));

        var sampled = cases.Select(row => originalDraws.First(draw => draw.MaterialChecksum == row.Material)).ToArray();
        var subset = new ParsedXbxScene
        {
            Materials = cases.Select(row => Assert.Single(original.Materials, m => m.Checksum == row.Material)).ToArray(),
            Sectors = [new XbxSector { BoneIndex = -1, Meshes = sampled }],
            Links = []
        };
        var document = ModelDocument.CreateNative("Skate Shop terrain samples", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(subset, textures) { IsP8Ps3Park = true });
        MeshModelParser.AppendXbxMaterials(document, subset);
        XbxGeometryWriter.PopulateXbxScene(document, subset, textures);
        Assert.Equal(cases.Length, document.Meshes.Count);

        using var payload = new MemoryStream();
        BlendPackageWriter.Write(document, payload, "skateshop.blend");
        payload.Position = 0;
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        using var manifest = JsonDocument.Parse(ReadEntry(archive, "manifest.json"));
        var materials = manifest.RootElement.GetProperty("Materials");
        var meshes = manifest.RootElement.GetProperty("Meshes");
        for (var i = 0; i < cases.Length; i++)
        {
            var (checksum, ambient, shadow) = cases[i];
            var draw = Assert.Single(document.Meshes[i].Primitives);
            Assert.Equal(i, draw.MaterialIndex);
            var material = materials[i];
            var primitive = Assert.Single(meshes[i].GetProperty("Primitives").EnumerateArray());
            if (shadow == 0)
            {
                Assert.Null(draw.P8Ps3TerrainLighting);
                Assert.False(material.TryGetProperty("P8Ps3TerrainLighting", out _));
                Assert.False(primitive.TryGetProperty("P8Ps3TerrainCoordinates", out _));
                continue;
            }

            var lighting = Assert.IsType<P8Ps3TerrainLighting>(draw.P8Ps3TerrainLighting);
            Assert.Equal((ambient, shadow), (lighting.Ambient, lighting.Shadow));
            var source = material.GetProperty("P8Ps3TerrainLighting");
            Assert.Equal(checksum.ToString("X8"), source.GetProperty("MaterialChecksum").GetString());
            Assert.Collection(source.GetProperty("Samplers").EnumerateArray(),
                sampler => AssertSampler(sampler, "m_sampAmbientMap", 1, 5, ambient),
                sampler => AssertSampler(sampler, "m_sampShadowMap", 2, 6, shadow));

            var coordinates = primitive.GetProperty("P8Ps3TerrainCoordinates");
            var uv5 = OriginalModelUvs(sampled[i], 5);
            var uv6 = OriginalModelUvs(sampled[i], 6);
            if (i == 0)
            {
                Assert.False(uv5.SequenceEqual(uv6));
            }
            Assert.Equal(uv5, lighting.Uv5);
            Assert.Equal(uv6, lighting.Uv6);
            AssertUvBytes(coordinates.GetProperty("Uv5Buffer").GetString()!, uv5);
            AssertUvBytes(coordinates.GetProperty("Uv6Buffer").GetString()!, uv6);
        }

        Assert.Equal(4, archive.Entries.Count(entry =>
            entry.FullName.StartsWith("native-p8-ps3-terrain/", StringComparison.Ordinal)));

        void AssertSampler(JsonElement sampler, string role, int unit, int uv, uint checksum)
        {
            var path = $"native-p8-ps3-terrain/{checksum:X8}.png";
            Assert.Equal(role, sampler.GetProperty("Name").GetString());
            Assert.Equal(unit, sampler.GetProperty("TextureUnit").GetInt32());
            Assert.Equal(uv, sampler.GetProperty("UvInput").GetInt32());
            Assert.Equal(checksum.ToString("X8"), sampler.GetProperty("Checksum").GetString());
            Assert.Equal(path, sampler.GetProperty("PngPath").GetString());
            var originalPng = textures(checksum);
            Assert.NotNull(originalPng);
            Assert.Equal(originalPng, ReadEntry(archive, path));
        }

        void AssertUvBytes(string path, Vector2[] expected)
        {
            var bytes = ReadEntry(archive, path);
            Assert.Equal(expected.Length * 8, bytes.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(BitConverter.SingleToUInt32Bits(expected[i].X), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 8)));
                Assert.Equal(BitConverter.SingleToUInt32Bits(expected[i].Y), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 8 + 4)));
            }
        }
    }

    private static Vector2[] OriginalModelUvs(XbxMesh draw, int lane) => draw.FaceIndices.Chunk(3)
        .Where(triangle => !ModelDocumentGeometryAdapter.IsDegenerate(draw.Vertices[triangle[0]].Position,
            draw.Vertices[triangle[1]].Position, draw.Vertices[triangle[2]].Position))
        .SelectMany(static triangle => triangle)
        .Select(index => draw.ExtraTexCoords[lane - 1][index])
        .Select(static uv => new Vector2(uv.X, 1f - uv.Y))
        .ToArray();

    private static byte[] ReadEntry(ZipArchive archive, string path)
    {
        var entry = Assert.Single(archive.Entries, entry => entry.FullName == path);
        using var input = entry.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }
}
