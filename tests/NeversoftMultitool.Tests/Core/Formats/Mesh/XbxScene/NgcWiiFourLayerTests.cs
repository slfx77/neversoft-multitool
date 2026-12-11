// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NgcWiiFourLayerTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailAlpsAndEdinburghPreserveTheFourLayerBindings()
    {
        const string build = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";
        var root = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "worlds", "worldZones");
        (string Zone, int Draws)[] expected = [("z_alp", 2), ("z_alpsr2", 2), ("Z_EDN", 4), ("z_ednmr1", 4), ("z_ednsr1", 4)];
        Assert.SkipUnless(expected.All(item => File.Exists(ZonePath(root, item.Zone))),
            "The original Downhill Jam Alps and Edinburgh zones are unavailable.");

        foreach (var (zone, draws) in expected)
        {
            using var archive = ArchiveFileSystem.TryOpen(ZonePath(root, zone));
            Assert.NotNull(archive);
            var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
            Assert.NotNull(backend);
            var geometry = Assert.Single(backend.Entries, entry => entry.PakTypeHash == 0x7EA7357Bu);
            var source = new ArchiveAssetSource(backend, geometry);
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = source,
                FileName = source.EntryName,
                OutputStem = zone,
                SourceKind = ModelSourceKind.XbxScene,
                CancellationToken = TestContext.Current.CancellationToken
            });

            var material = Assert.Single(document.Materials, item => item.NativeMetadata.OfType<NgcWiiFourLayerRenderMetadata>().Any());
            var state = Assert.Single(material.NativeMetadata.OfType<NgcWiiFourLayerRenderMetadata>());
            Assert.Equal(-1f, state.UVelocity);
            Assert.Equal(new[] { 3.96875f, 0, -4, 3.96875f }, state.Layers.Select(layer => layer.LodBias));
            Assert.Equal(new[] { (32, 64), (16, 32), (8, 16) }, state.Layers[2].MipLevels.Select(mip => (mip.Width, mip.Height)));
            if (zone == "z_alp")
            {
                // The second selector's transparent RGB remains present in the source CMPR green mask.
                var level = state.Layers[0].MipLevels[0];
                Assert.Equal(32, level.Rgba[((level.Height - 1) * level.Width + 6) * 4 + 3]);
            }
            var selected = document.Meshes.SelectMany(mesh => mesh.Primitives).Where(primitive => primitive.WiiFourLayerUvs is not null).ToArray();
            Assert.Equal(draws, selected.Length);
            Assert.Equal(draws * 4, selected.Sum(primitive => primitive.TriangleCount));
            AssertGlbLayers(document, state, draws);
            AssertBlenderLayers(document, state, draws);
        }
    }

    private static string ZonePath(string root, string zone) => Path.Combine(root, zone, $"{zone.ToLowerInvariant()}.pak.ngc");

    private static void AssertGlbLayers(ModelDocument document, NgcWiiFourLayerRenderMetadata state, int draws)
    {
        var (bytes, _) = new GltfModelExporter().BuildGlbBytes(document);
        using var stream = new MemoryStream(Assert.IsType<byte[]>(bytes), writable: false);
        var model = ModelRoot.ReadGLB(stream);
        var material = Assert.Single(model.LogicalMaterials, item => item.Extras?[WiiGxFourLayerExport.MaterialKey] is not null);
        var layers = material.Extras![WiiGxFourLayerExport.MaterialKey]!["layers"]!;
        for (var lane = 0; lane < 4; lane++)
        {
            var texture = model.LogicalTextures[layers[lane]!["texture"]!.GetValue<int>()];
            Assert.True(texture.PrimaryImage.Content.Content.Span.SequenceEqual(state.Layers[lane].MipLevels[0].GetPngBytes()));
        }
        var primitives = model.LogicalMeshes.SelectMany(mesh => mesh.Primitives).Where(primitive => primitive.Material == material).ToArray();
        Assert.Equal(draws, primitives.Length);
        Assert.All(primitives, primitive => Assert.All(Enumerable.Range(0, 4),
            lane => Assert.NotNull(primitive.GetVertexAccessor($"TEXCOORD_{lane}"))));
        var chains = model.DefaultScene!.Extras![WiiGxCoverageMipExport.LibraryKey]!["chains"]!.AsArray();
        var chain = Assert.Single(chains, item => item!["id"]!.GetValue<int>() == state.Layers[2].TextureIndex);
        Assert.Equal(3, chain!["levels"]!.AsArray().Count);
    }

    private static void AssertBlenderLayers(ModelDocument document, NgcWiiFourLayerRenderMetadata state, int draws)
    {
        using var payload = new MemoryStream();
        BlendPackageWriter.Write(document, payload, "retail-four-layer.blend");
        payload.Position = 0;
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
        using var manifestStream = zip.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var primitives = manifest.RootElement.GetProperty("Meshes").EnumerateArray()
            .SelectMany(mesh => mesh.GetProperty("Primitives").EnumerateArray())
            .Where(primitive => primitive.TryGetProperty("WiiFourLayerCoordinates", out var uv) && uv.ValueKind == JsonValueKind.Object).ToArray();
        Assert.Equal(draws, primitives.Length);
        foreach (var primitive in primitives)
        {
            var count = primitive.GetProperty("VertexCount").GetInt32();
            var coords = primitive.GetProperty("WiiFourLayerCoordinates");
            Assert.Equal(count * 8, zip.GetEntry(coords.GetProperty("Uv2Buffer").GetString()!)!.Length);
            Assert.Equal(count * 8, zip.GetEntry(coords.GetProperty("Uv3Buffer").GetString()!)!.Length);
        }
        var texture = manifest.RootElement.GetProperty("Textures")[state.Layers[2].TextureIndex];
        var mips = texture.GetProperty("NativeWiiCoverageMipLevels");
        Assert.Equal(3, mips.GetArrayLength());
        Assert.Equal(8 * 16 * 4, zip.GetEntry(mips[2].GetProperty("RgbaPath").GetString()!)!.Length);
    }
}
