// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ProvingGroundPs3ParkTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Bedroom", "z_bedroom", 20, 72, 2779)]
    [InlineData("BW Bridge", "z_bw_bridge", 363, 698, 50388)]
    [InlineData("Your Skate Lounge", "z_crib", 36, 63, 1315)]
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
            SourceKind = ModelSourceKind.XbxScene, CancellationToken = token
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
        if (zone == "z_crib")
        {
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

    private static void CheckWaterReflection(string package, XbxMaterial[] materials)
    {
        var water = Assert.Single(materials, m => m.Checksum == 0x84AF582C);
        var shader = Assert.IsType<NextGenPs3MaterialInfo>(water.NextGenPs3);
        Assert.Null(shader.DiffuseTextureIndex);
        Assert.Equal(0xF85AE576u, shader.TextureChecksums[3]);
        var cube = Assert.IsType<Ps3Bc1Cubemap>(water.ProvingGroundWaterReflection);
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
