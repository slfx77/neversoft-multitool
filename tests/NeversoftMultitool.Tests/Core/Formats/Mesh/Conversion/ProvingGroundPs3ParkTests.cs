// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ProvingGroundPs3ParkTests(TestPaths paths)
{
    [CorpusFact]
    public void WarehouseDecalUsesItsDeclaredEnvironmentBase()
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)");
        var profile = new Ps3ParkPackage.Profile("Warehouse", "z_crib_default", 0x2C3B5ADC, 0x8864B978,
            0, 0x3F57C28A, 0xEA151F1C, ".scn.ps3");
        Assert.SkipWhen(Ps3ParkPackage.FindPrimaryPackage(profile, root) is null, "Retail Warehouse PS3 zone unavailable.");
        var token = TestContext.Current.CancellationToken;
        using var package = Ps3ParkPackage.TryOpen(profile, root, token);
        Assert.NotNull(package);
        var scene = Project8Ps3ParkSceneFile.ParseProvingGround(package.Main.ReadBytes(), package.GeometryVram.ReadBytes(), token);
        var material = Assert.Single(scene.Materials, item => item.Checksum == 0xA6FE10BD);
        var shader = Assert.IsType<NextGenPs3MaterialInfo>(material.NextGenPs3);
        Assert.Equal(0x2269508Bu, shader.ShaderChecksum);
        Assert.Equal(0, shader.DiffuseTextureIndex);
        Assert.Equal(0, material.ProvingGroundDiffuseUv);
        Assert.Equal(1f, material.ProvingGroundDiffuseTiling);
        var pass = Assert.Single(material.Passes);
        Assert.Equal(0x07DAA5F7u, pass.TextureChecksum);
        Assert.Equal(new System.Numerics.Vector3(0.78039223f, 0.82745105f, 0.81960791f), pass.Color);
        var draw = Assert.Single(scene.Sectors.SelectMany(sector => sector.Meshes),
            mesh => mesh.MaterialChecksum == material.Checksum);
        Assert.Equal(136, draw.TriangleCount);
        Assert.Null(P8Ps3ParkUvs.Select(draw, material).Diffuse);
    }

    [CorpusTheory]
    [InlineData("Bedroom", "z_bedroom", 20, 72, 2779)]
    [InlineData("BW Bridge", "z_bw_bridge", 363, 698, 50388)]
    [InlineData("PB Bridge", "z_pb_bridge", 428, 1056, 52006)]
    [InlineData("Your Skate Lounge", "z_crib", 36, 63, 1315)]
    [InlineData("Bell", "z_bell", 364, 779, 76940)]
    public void OriginalPackagesSupplyNamedTerrainAndBaseImages(
        string name, string zone, int sectors, int draws, int sourceTriangles)
    {
        var root = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)");
        var packages = ProvingGroundPs3ParkSource.FindPackages(root);
        Assert.SkipWhen(!Directory.Exists(root) || packages.Count == 0, "Retail Proving Ground PS3 zones unavailable.");
        var package = Assert.Single(packages, p => Path.GetFileName(p).Equals(zone + ".pak.ps3", StringComparison.OrdinalIgnoreCase));
        var token = TestContext.Current.CancellationToken;
        using var park = ProvingGroundPs3ParkSource.TryOpen(package, token);
        Assert.NotNull(park);
        Assert.Equal(name, park.Name);
        Assert.Equal(zone, park.Zone);
        var main = Assert.IsType<ArchiveAssetSource>(park.Main);
        var geometry = Assert.IsType<ArchiveAssetSource>(park.GeometryVram);
        Assert.Equal(main.Entry.PakFullNameChecksum, geometry.Entry.PakParentChecksum);
        var doc = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = main, FileName = main.EntryName, OutputStem = zone,
            SourceKind = ModelSourceKind.XbxScene, IncludeCollisionOverlay = zone == "z_bell", CancellationToken = token
        });
        var native = Assert.IsType<XbxSceneNativeSource>(doc.NativeSource);
        Assert.True(native.IsProvingGroundPs3Park);
        Assert.True(doc.PreserveVertexNormals);
        Assert.Equal(sectors, native.Scene.Sectors.Length);
        Assert.Equal(draws, native.Scene.Sectors.Sum(s => s.Meshes.Length));
        Assert.Equal(sourceTriangles, native.Scene.Sectors.SelectMany(s => s.Meshes).Sum(m => m.FaceIndices.Length / 3));
        Assert.True(BlendPackageManifest.FromDocument(doc, "level.blend").FrameParkOnOpen);
        Assert.True(ProvingGroundPs3ParkSceneAdapter.TryAdapt(doc, main.DisplayName, out var shown, out var reason, token), reason);
        Assert.Equal(doc.TriangleCount, shown.Meshes.SelectMany(m => m.Primitives).Sum(p => p.Indices.Count / 3));
        Assert.Equal(doc.Textures.Count, shown.Images.Count);
        var expectedImages = native.Scene.Materials.Where(m => m.NextGenPs3?.DiffuseTextureIndex is not null)
            .Select(m => m.Passes[0].TextureChecksum).Where(key => key != 0).Distinct().Order();
        Assert.Equal(expectedImages, doc.Textures.Select(t => t.NativeChecksum!.Value).Order());
        Assert.NotEmpty(doc.Materials.Where(m => m.TextureIndex.HasValue));
        if (zone == "z_bell")
        {
            Assert.Equal(0xF0AD910Fu, main.Entry.PakFullNameChecksum);
            Assert.Equal(0xE3C10959u, geometry.Entry.PakFullNameChecksum);
            Assert.Equal(116, shown.Images.Count);
            var bellTexture = AssertBellDiffuse(native.Scene.Materials, shown);
            var texture = doc.Textures[bellTexture];
            var originalLowerMips = texture.AuthoredLowerMips;
            texture.AuthoredLowerMips = null;
            Assert.False(ProvingGroundPs3ParkSceneAdapter.TryAdapt(doc, main.DisplayName, out _, out var missingMips, token));
            Assert.Equal("The original billboard diffuse mip chain is missing.", missingMips);
            Assert.NotEmpty(texture.PngBytes!);
            texture.AuthoredLowerMips = originalLowerMips;
            var maskBytes = Assert.IsType<byte[]>(native.TextureProvider?.Invoke(ProvingGroundBellBillboardDraw.MaskTexture));
            using var mask = Image.Load<Rgba32>(maskBytes);
            Assert.Equal(32, mask.Width);
            Assert.Equal(32, mask.Height);
            mask.ProcessPixelRows(rows =>
            {
                for (var y = 0; y < rows.Height; y++)
                {
                    foreach (var pixel in rows.GetRowSpan(y))
                    {
                        Assert.Equal(new Rgba32(255, 255, 255, 255), pixel);
                    }
                }
            });
            var collision = Assert.Single(doc.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
            Assert.Equal("z_bell_0005C7E0.hkc.ps3", collision.CompanionName);
            Assert.Equal(788, collision.ObjectCount);
            Assert.Equal(36584, collision.TriangleCount);
            Assert.Equal(76896, doc.TriangleCount - collision.TriangleCount);
            Assert.Equal(7, native.Scene.Sectors.SelectMany(sector => sector.Meshes)
                .Count(mesh => mesh.MaterialChecksum == 0xD79CFB6F && mesh.BsphereRadius == 0));
            var bright = Array.FindIndex(native.Scene.Materials, material => material.Checksum == 0x80092711);
            Assert.True(bright >= 0);
            Assert.Equal(new Vector4(1.5f, 1.5f, 1.5f, 1f), shown.Materials[bright].BaseColor);
            var billboards = shown.Nodes.Where(node => node.Billboard is not null).ToArray();
            Assert.Equal(10, billboards.Length);
            var camera = new CameraPose(new Vector3(50f, 80f, 100f), new Vector3(1f, -.2f, -1f),
                new Vector3(.1f, 1f, .1f));
            foreach (var node in billboards)
            {
                var declaration = Assert.IsType<SceneBillboard>(node.Billboard);
                var draw = Assert.Single(doc.Meshes[node.MeshIndex!.Value].Primitives);
                var raw = Assert.Single(draw.NativeMetadata.OfType<ProvingGroundBellBillboardMetadata>());
                Assert.Equal(raw.Pivot, declaration.Pivot);
                Assert.Equal(raw.Pivot, declaration.Anchor);
                Assert.Equal(draw.Vertices.Length, draw.SecondaryTexCoords!.Length);
                var transform = SceneBillboardEvaluator.Evaluate(declaration, Matrix4x4.Identity, camera);
                foreach (var vertex in draw.Vertices)
                {
                    var offset = vertex.Position - raw.Pivot;
                    var expected = raw.Pivot + camera.Right * offset.X + camera.Up * offset.Y - camera.Forward * offset.Z;
                    Assert.InRange(Vector3.Distance(expected, Vector3.Transform(vertex.Position, transform)), 0f, .0002f);
                }
            }
        }
        if (zone == "z_crib")
        {
            var warehouse = Assert.IsType<ProvingGroundWarehousePlacements>(native.WarehousePlacements);
            Assert.Equal(43, warehouse.Items.Count);
            Assert.Equal(0xE4F0D254u, warehouse.Items[0].Prop.ModelKey);
            Assert.Equal(0xF30E2F0Fu, warehouse.Items[^1].Prop.ModelKey);
            Assert.Equal(0x3F19314Au, main.Entry.PakFullNameChecksum);
            Assert.Equal(0x98D83518u, main.Entry.PakParentChecksum);
            var dictionary = Assert.Single(main.Backend.Entries, entry => entry.PakFullNameChecksum == 0x98D83518u);
            Assert.Equal(0u, dictionary.PakParentChecksum);
            Assert.Equal(0x2C75A91Cu, geometry.Entry.PakFullNameChecksum);
            var textureVram = Assert.Single(geometry.Backend.Entries, entry => entry.PakFullNameChecksum == 0xF937748Au);
            Assert.Equal(dictionary.PakFullNameChecksum, textureVram.PakParentChecksum);
            Assert.Equal(21, doc.Textures.Count);
            Assert.Equal(50, doc.Materials.Count(material => material.TextureIndex.HasValue));
            Assert.DoesNotContain(native.Scene.Materials, material => material.NextGenPs3?.ProvingGroundWater is not null);
        }
        if (zone == "z_bw_bridge")
        {
            CheckWaterReflection(package, native.Scene.Materials);
            ProvingGroundPs3WaterTests.VerifyDirectBlenderPackage(doc);
        }
        if (zone == "z_pb_bridge")
        {
            Assert.Equal(0x6C0BFD83u, main.Entry.PakFullNameChecksum);
            Assert.Equal(0xCBCAF9D1u, main.Entry.PakParentChecksum);
            Assert.Equal(0x7F6765D5u, geometry.Entry.PakFullNameChecksum);
            Assert.Equal(51890, doc.TriangleCount);
            Assert.Equal(144, shown.Images.Count);
            var secondUvMaterial = Assert.Single(native.Scene.Materials, item => item.Checksum == 0x5F6B9F28u);
            Assert.Equal(1, secondUvMaterial.ProvingGroundDiffuseUv);
            Assert.Equal(1f, secondUvMaterial.ProvingGroundDiffuseTiling);
            Assert.Equal(0x0145B3EAu, Assert.Single(secondUvMaterial.Passes).TextureChecksum);
            var tiledMaterial = Assert.Single(native.Scene.Materials, item => item.Checksum == 0x9C479C0Cu);
            Assert.Equal(0, tiledMaterial.ProvingGroundDiffuseUv);
            Assert.Equal(0.75f, tiledMaterial.ProvingGroundDiffuseTiling);
            Assert.Equal(0x98A70145u, Assert.Single(tiledMaterial.Passes).TextureChecksum);
            var draw = native.Scene.Sectors.SelectMany(s => s.Meshes).ElementAt(115);
            Assert.Equal(0xA4C762B1u, draw.MaterialChecksum);
            Assert.Equal((ushort)0xFFFF, BitConverter.HalfToUInt16Bits((Half)draw.Vertices[6].TexCoord.X));
            var material = Assert.Single(native.Scene.Materials, item => item.Checksum == draw.MaterialChecksum);
            var diffuse = Assert.IsType<System.Numerics.Vector2[]>(P8Ps3ParkUvs.Select(draw, material).Diffuse);
            Assert.All(diffuse, uv => Assert.Equal(new System.Numerics.Vector2(0f, material.ProvingGroundDiffuseTiling), uv));
            var duplicate = draw.ExtraTexCoords[1];
            var original = duplicate[0];
            try
            {
                duplicate[0] = System.Numerics.Vector2.Zero;
                Assert.Throws<InvalidDataException>(() => P8Ps3ParkUvs.Select(draw, material));
            }
            finally
            {
                duplicate[0] = original;
            }

            // The source factors stay available for console pass rendering. Portable opaque materials write alpha one.
            (uint Checksum, float Factor)[] opaqueFactors =
                [(0x9B11B326, 1.5f), (0x8A4E0BFF, 1.4f), (0x9D8FAC31, 1.4f)];
            foreach (var (checksum, factor) in opaqueFactors)
            {
                var index = Array.FindIndex(native.Scene.Materials, item => item.Checksum == checksum);
                Assert.True(index >= 0);
                Assert.Equal(factor, native.Scene.Materials[index].Passes[0].ColorW);
                Assert.Equal(ModelAlphaMode.Opaque, doc.Materials[index].AlphaMode);
                Assert.Equal(1f, doc.Materials[index].BaseColor.W);
            }
        }
        if (zone == "z_bedroom")
        {
            var drawsWithNan = native.Scene.Sectors.SelectMany(s => s.Meshes)
                .Where(m => m.Vertices.Any(v => float.IsNaN(v.TexCoord.X))).ToArray();
            Assert.Equal(2, drawsWithNan.Length);
            foreach (var draw in drawsWithNan)
            {
                var material = Assert.Single(native.Scene.Materials, m => m.Checksum == draw.MaterialChecksum);
                var projected = P8Ps3ParkUvs.Select(draw, material).Diffuse;
                Assert.NotNull(projected);
                var corners = Enumerable.Range(0, draw.Vertices.Length)
                    .Where(i => float.IsNaN(draw.Vertices[i].TexCoord.X)).ToArray();
                Assert.Equal(4, corners.Length);
                foreach (var i in corners)
                {
                    Assert.Equal((ushort)0x7FFF, BitConverter.HalfToUInt16Bits((Half)draw.Vertices[i].TexCoord.X));
                    Assert.Equal(0f, projected[i].X);
                    Assert.Equal(material.ProvingGroundDiffuseTiling, projected[i].Y);
                }
            }
        }
    }

    private static int AssertBellDiffuse(XbxMaterial[] sourceMaterials, Slfx77.Multitool.Core.Models.ModelDocument shown)
    {
        var material = Array.FindIndex(sourceMaterials,
            source => source.Checksum == ProvingGroundBellBillboardDraw.Material);
        Assert.True(material >= 0);
        var binding = Assert.IsType<SceneTextureBinding>(shown.Materials[material].Texture);
        var sampler = shown.Samplers[binding.SamplerIndex];
        Assert.Equal(SceneTextureWrap.Repeat, sampler.WrapU);
        Assert.Equal(SceneTextureWrap.Repeat, sampler.WrapV);
        Assert.Equal(SceneTextureFilter.LinearMipmapLinear, sampler.MinFilter);
        Assert.Equal(SceneTextureFilter.Linear, sampler.MagFilter);
        Assert.Equal(new SceneTextureAnisotropy(2), sampler.Anisotropy);

        var levels = shown.Images[binding.ImageIndex].MipLevels;
        Assert.Equal(new[] { 64, 32, 16, 8, 4 }, levels.Select(level => level.Width));
        var centers = new Rgba32[]
        {
            new(113, 116, 101, 255), new(120, 123, 110, 255), new(107, 109, 99, 255),
            new(140, 142, 123, 255), new(151, 154, 137, 255)
        };
        for (var level = 0; level < levels.Count; level++)
        {
            var mip = levels[level];
            Assert.Equal(mip.Width, mip.Height);
            using var pixels = Image.Load<Rgba32>(mip.CopyContent());
            Assert.Equal(centers[level], pixels[mip.Width / 2, mip.Height / 2]);
            if (mip.Width == 4)
            {
                Assert.Equal(new Rgba32(189, 186, 165, 56), pixels[0, 0]);
            }
        }
        return binding.ImageIndex;
    }

    private static void CheckWaterReflection(string package, XbxMaterial[] materials)
    {
        var water = Assert.Single(materials, m => m.Checksum == 0x84AF582C);
        var shader = Assert.IsType<NextGenPs3MaterialInfo>(water.NextGenPs3);
        Assert.Null(shader.DiffuseTextureIndex);
        Assert.Equal(0xF85AE576u, shader.TextureChecksums[3]);
        var cube = Assert.IsType<Ps3Bc1Cubemap>(water.Ps3WaterReflection);
        Assert.Equal((0xF85AE576u, 128, 0xAAE4u), (cube.Checksum, cube.Size, cube.ChannelRemap));

        // Independent offsets in the original PS3 release packages: dictionary member, TVX member,
        // and the six BC1 faces inside that TVX. Compare every source row without the 2D export flip.
        using var header = File.OpenRead(package);
        header.Position = 0xB720;
        var dictionary = new byte[0x6200];
        header.ReadExactly(dictionary);
        var twin = Path.Combine(Path.GetDirectoryName(package)!, "Z_BW_BRIDGE_VRAM.PAK.PS3");
        using var file = File.OpenRead(twin);
        file.Position = 0x180;
        var vram = new byte[0x87500];
        file.ReadExactly(vram);
        for (var face = 0; face < 6; face++)
        {
            var original = vram.AsSpan(0x7B500 + face * 0x2000, 0x2000);
            Assert.True(original.SequenceEqual(cube.GetFace(face).Span), $"RSX face {face}");
        }

        // The neighboring 128×128 BC3 normal has six mips and a clear cubemap bit.
        Assert.Null(NextGenTexFile.ReadPs3Bc1Cubemap(dictionary, vram, 0x9FDAC991));
        Assert.Null(NextGenTexFile.ReadPs3Bc1Cubemap(dictionary, vram.AsSpan(0, vram.Length - 1), cube.Checksum));
        // An invalid per-record auxiliary pointer leaves the optional cube unresolved.
        const int cubeAuxPointer = 0x1840 + 30 * 48 + 0x28;
        dictionary[cubeAuxPointer] ^= 0x80;
        Assert.Null(NextGenTexFile.ReadPs3Bc1Cubemap(dictionary, vram, cube.Checksum));
        dictionary[cubeAuxPointer] ^= 0x80;
        // Removing the cube flag must reject the exact same six-face allocation.
        dictionary[0x1840 + 204 * 48 + 30 * 24 + 3] = 0;
        Assert.Null(NextGenTexFile.ReadPs3Bc1Cubemap(dictionary, vram, cube.Checksum));
    }

    [Fact]
    public void OnlyNamedPrimaryZonesAreOffered()
    {
        Assert.True(ProvingGroundPs3ParkSource.TryGetRegion("Z_BW_BRIDGE.PAK.PS3", out var name, out var zone));
        Assert.Equal(("BW Bridge", "z_bw_bridge"), (name, zone));
        Assert.False(ProvingGroundPs3ParkSource.TryGetRegion("Z_BW_BRIDGE_VRAM.PAK.PS3", out _, out _));
        Assert.False(ProvingGroundPs3ParkSource.TryGetRegion("Z_BRIDGE.PAK.PS3", out _, out _));
    }
}
