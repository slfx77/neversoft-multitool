// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using SharedModels = Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class P8Ps3TerrainLightingTests(TestPaths paths)
{
    [Fact]
    public void NativeLightingPreservesPhysicalUvStreamsWithoutReopeningLegacyDiffuse()
    {
        var reads = new List<uint>();
        var document = CreateSynthetic(reads.Add);
        var token = TestContext.Current.CancellationToken;
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, "diffuse-only", out var legacy, out var reason, token), reason);
        Assert.NotNull(legacy);
        Assert.Empty(reads);
        Assert.Single(legacy.Images);

        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, "terrain", out var scene,
            out var lighting, out reason, token), reason);
        Assert.NotNull(scene);
        var draw = Assert.Single(lighting);
        Assert.Equal((0, 0), (draw.MeshIndex, draw.PrimitiveIndex));
        Assert.Collection(reads, key => Assert.Equal(2u, key), key => Assert.Equal(3u, key));
        Assert.Equal(3, scene.Images.Count);
        var primitive = Assert.Single(scene.Meshes[0].Primitives);
        var original = Assert.IsType<P8Ps3TerrainLighting>(document.Meshes[0].Primitives[0].P8Ps3TerrainLighting);
        AssertAttribute(primitive.Attributes[draw.AmbientAttribute], "UV5", "neversoft.p8.ps3.terrain.uv5", original.Uv5);
        AssertAttribute(primitive.Attributes[draw.ShadowAttribute], "UV6", "neversoft.p8.ps3.terrain.uv6", original.Uv6);
        var expected = original.Uv5.ToArray();
        original.Uv5[0] = new Vector2(99);
        AssertAttribute(primitive.Attributes[draw.AmbientAttribute], "UV5", "neversoft.p8.ps3.terrain.uv5", expected);
    }

    [Fact]
    public void NativeLightingRejectsMismatchedSourceAndMissingOptionalImageWithoutLosingDiffuse()
    {
        var token = TestContext.Current.CancellationToken;
        foreach (var missingImage in new[] { false, true })
        {
            var document = CreateSynthetic(missingImage: missingImage);
            var primitive = document.Meshes[0].Primitives[0];
            if (!missingImage)
            {
                primitive.P8Ps3TerrainLighting = primitive.P8Ps3TerrainLighting! with { Shadow = 99 };
            }
            Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, "unresolved-lighting", out var scene,
                out var lighting, out var reason, token), reason);
            Assert.NotNull(scene);
            Assert.Empty(lighting);
            Assert.Single(scene.Images);
            var diffuse = Assert.Single(scene.Meshes[0].Primitives);
            Assert.Empty(diffuse.Attributes);
            Assert.Equal(primitive.Indices, diffuse.Indices);
            Assert.Equal(new SharedModels.SceneTextureBinding(0, 0), scene.Materials[0].Texture);
        }
    }

    [Fact]
    public void NativeLightingSkipsUnreachableMeshesAndUsesCompactedPrimitiveIdentity()
    {
        var document = CreateSynthetic();
        var original = document.Meshes[0].Primitives[0];
        document.Meshes[0].Primitives.Insert(0, new ModelPrimitive
        {
            Name = "empty", MaterialIndex = 0, Vertices = [], Indices = []
        });
        var unreachable = new ModelMesh { Name = "unreachable" };
        unreachable.Primitives.Add(original);
        document.Meshes.Add(unreachable);
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, "reachable-terrain", out var scene,
            out var lighting, out var reason, TestContext.Current.CancellationToken), reason);
        Assert.NotNull(scene);
        var draw = Assert.Single(lighting);
        Assert.Equal((0, 0), (draw.MeshIndex, draw.PrimitiveIndex));
        Assert.Equal(original.Name, Assert.Single(scene.Meshes[0].Primitives).Name);
        Assert.Empty(Assert.Single(scene.Meshes[1].Primitives).Attributes);
    }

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
        var textures = park.LoadTextures(original, token).Diffuse;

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
        var supplyAuxiliary = true;
        var auxiliary = cases.SelectMany(static row => new[] { row.Ambient, row.Shadow }).ToHashSet();
        var document = ModelDocument.CreateNative("Skate Shop terrain samples", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(subset, checksum => supplyAuxiliary || !auxiliary.Contains(checksum)
                ? textures(checksum) : null) { IsP8Ps3Park = true });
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

        // The native adapter compacts empty draws; its routes must use the resulting primitive ordinals.
        document.Meshes[0].Primitives.Insert(0, new ModelPrimitive
        {
            Name = "empty preceding draw", MaterialIndex = 0, Vertices = [], Indices = []
        });
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, "retail-skateshop-terrain", out var scene,
            out var nativeLighting, out var reason, token), reason);
        Assert.NotNull(scene);
        Assert.Equal(3, nativeLighting.Count);
        Assert.Equal(document.Textures.Count + 4, scene.Images.Count);
        for (var i = 0; i < nativeLighting.Count; i++)
        {
            var draw = nativeLighting[i];
            Assert.Equal(i, draw.MeshIndex);
            Assert.Equal(0, draw.PrimitiveIndex);
            var primitive = Assert.Single(scene.Meshes[draw.MeshIndex].Primitives);
            Assert.Equal(i, primitive.MaterialIndex);
            Assert.Equal(document.Meshes[i].Primitives[^1].Indices, primitive.Indices);
            Assert.Equal(2, primitive.Attributes.Count);
            AssertAttribute(primitive.Attributes[draw.AmbientAttribute], "UV5", "neversoft.p8.ps3.terrain.uv5",
                OriginalModelUvs(sampled[i], 5));
            AssertAttribute(primitive.Attributes[draw.ShadowAttribute], "UV6", "neversoft.p8.ps3.terrain.uv6",
                OriginalModelUvs(sampled[i], 6));
            Assert.Equal(textures(cases[i].Ambient), scene.Images[draw.Ambient.ImageIndex].CopyContent());
            Assert.Equal(textures(cases[i].Shadow), scene.Images[draw.Shadow.ImageIndex].CopyContent());
            Assert.InRange(draw.Ambient.SamplerIndex, 0, scene.Samplers.Count - 1);
            Assert.InRange(draw.Shadow.SamplerIndex, 0, scene.Samplers.Count - 1);
        }
        Assert.Equal(nativeLighting[0].Ambient, nativeLighting[1].Ambient);
        Assert.Equal(nativeLighting[0].Shadow, nativeLighting[1].Shadow);
        Assert.NotEqual(nativeLighting[0].Ambient.ImageIndex, nativeLighting[2].Ambient.ImageIndex);
        Assert.NotEqual(nativeLighting[0].Shadow.ImageIndex, nativeLighting[2].Shadow.ImageIndex);
        Assert.Empty(Assert.Single(scene.Meshes[3].Primitives).Attributes);

        // Missing optional originals keep the ordinary diffuse scene, without inventing lighting samples.
        supplyAuxiliary = false;
        Assert.True(P8Ps3ParkSceneAdapter.TryAdapt(document, "retail-skateshop-missing-lighting", out var diffuse,
            out var missingLighting, out reason, token), reason);
        Assert.NotNull(diffuse);
        Assert.Empty(missingLighting);
        Assert.Equal(document.Textures.Count, diffuse.Images.Count);
        for (var i = 0; i < cases.Length; i++)
        {
            var primitive = Assert.Single(diffuse.Meshes[i].Primitives);
            Assert.Empty(primitive.Attributes);
            Assert.Equal(scene.Meshes[i].Primitives[0].Vertices, primitive.Vertices);
            Assert.Equal(scene.Meshes[i].Primitives[0].Indices, primitive.Indices);
            Assert.Equal(scene.Materials[i].Texture, diffuse.Materials[i].Texture);
        }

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

    private static ModelDocument CreateSynthetic(Action<uint>? onRead = null, bool missingImage = false)
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aH1cAAAAASUVORK5CYII=");
        var nativeMaterial = new XbxMaterial
        {
            Checksum = 7, NumPasses = 1,
            Passes = [new XbxPass { TextureChecksum = 1, HasColor = true, Color = Vector3.One, ColorW = 1 }],
            P8Ps3Park = new(ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty,
                ["m_sampPass0Diffuse", "m_sampAmbientMap", "m_sampShadowMap"], false, 0),
            NextGenPs3 = new(0x961C0A84, [1, 2, 3], [], [Vector4.One],
                [15, 0x44, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 0)
        };
        var raw = new ParsedXbxScene { Materials = [nativeMaterial], Sectors = [], Links = [] };
        var document = ModelDocument.CreateNative("synthetic terrain", ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(raw, checksum =>
            {
                onRead?.Invoke(checksum);
                return missingImage && checksum == 3 ? null : png;
            }) { IsP8Ps3Park = true });
        var material = new RenderMaterial { Name = "terrain", BaseColor = Vector4.One, TextureIndex = 0, Unlit = true };
        material.NativeMetadata.Add(new P8Ps3ParkMaterialRenderMetadata(7, nativeMaterial.P8Ps3Park, nativeMaterial.NextGenPs3));
        document.Materials.Add(material);
        document.Textures.Add(new ModelTexture { Name = "diffuse", NativeChecksum = 1, PngBytes = png });
        var mesh = new ModelMesh { Name = "terrain" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "terrain draw", MaterialIndex = 0, Indices = [0, 1, 2],
            Vertices =
            [
                new(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ],
            P8Ps3TerrainLighting = new(2, 3,
                [new(.125f, .25f), new(.5f, .75f), new(-.5f, 1.25f)],
                [new(.875f, .125f), new(.625f, -.25f), new(1.5f, .5f)])
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "terrain", MeshIndex = 0 });
        return document;
    }

    private static void AssertAttribute(SharedModels.SceneAttributeStream attribute, string name,
        string semantic, IReadOnlyList<Vector2> expected)
    {
        Assert.Equal(name, attribute.Name);
        Assert.Equal(semantic, attribute.Semantic);
        Assert.Equal(SharedModels.SceneAttributeDomain.Vertex, attribute.Domain);
        Assert.Equal(SharedModels.SceneAttributeComponentType.Float32, attribute.ComponentType);
        Assert.Equal(2, attribute.Components);
        Assert.Equal(8, attribute.ByteStride);
        Assert.False(attribute.Normalized);
        Assert.Equal(expected.Count, attribute.Count);
        var bytes = attribute.CopyContent();
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(BitConverter.SingleToUInt32Bits(expected[i].X),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 8)));
            Assert.Equal(BitConverter.SingleToUInt32Bits(expected[i].Y),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 8 + 4)));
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
