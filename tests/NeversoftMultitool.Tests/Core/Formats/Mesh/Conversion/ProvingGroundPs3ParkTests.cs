// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ProvingGroundPs3ParkTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Bedroom", "z_bedroom", 20, 72, 2779)]
    [InlineData("BW Bridge", "z_bw_bridge", 363, 698, 50388)]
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

    [Fact]
    public void OnlyNamedPrimaryZonesAreOffered()
    {
        Assert.True(ProvingGroundPs3ParkSource.TryGetRegion("Z_BW_BRIDGE.PAK.PS3", out var name, out var zone));
        Assert.Equal(("BW Bridge", "z_bw_bridge"), (name, zone));
        Assert.False(ProvingGroundPs3ParkSource.TryGetRegion("Z_BW_BRIDGE_VRAM.PAK.PS3", out _, out _));
        Assert.False(ProvingGroundPs3ParkSource.TryGetRegion("Z_BRIDGE.PAK.PS3", out _, out _));
    }
}
