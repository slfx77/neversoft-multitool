// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NgcWiiOverlayTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailOpaqueOverlayKeepsItsOwnTextureCoordinatesAndSelectedCoverage()
    {
        const string build = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";
        var path = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build),
            "worlds", "worldZones", "z_mp08", "z_mp08.pak.ngc");
        Assert.SkipUnless(File.Exists(path), "The original Downhill Jam MP08 zone is unavailable.");
        using var archive = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var geometry = Assert.Single(backend.Entries, entry => entry.PakTypeHash == 0x7EA7357Bu);
        var source = new ArchiveAssetSource(backend, geometry);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "z_mp08",
            SourceKind = ModelSourceKind.XbxScene,
            CancellationToken = TestContext.Current.CancellationToken
        });

        var materials = document.Materials.SelectMany((material, index) =>
            material.NativeMetadata.OfType<NgcWiiOverlayRenderMetadata>().Select(state => (material, index, state))).ToArray();
        const uint nativeAlphaMaterial = 0x78805EBA;
        uint[] expected = [0xC0F0C3AB, 0x711867F4, 0xAE1C6A37, 0x92D1B259, 0x7A2836C7, 0x061F5762, nativeAlphaMaterial];
        Assert.Equal(expected.Order(), materials.Select(item => item.material.NativeMetadata
            .OfType<XbxMaterialRenderMetadata>().Single().Checksum).Order());
        Assert.All(materials, item => Assert.Equal(ModelAlphaMode.Opaque, item.material.AlphaMode));
        var native = Assert.Single(materials, item => item.material.NativeMetadata.OfType<XbxMaterialRenderMetadata>()
            .Single().Checksum == nativeAlphaMaterial);
        var greenMaterials = materials.Where(item => item.index != native.index).ToArray();
        var localIndex = Assert.Single(greenMaterials.Select(item => item.state.OverlayTextureIndex).Distinct());
        var overlay = document.Textures[localIndex];
        Assert.Equal(0xE9CFE4BEu, overlay.NativeChecksum);
        var projected = Assert.IsType<byte[]>(overlay.PngBytes);
        using var image = Image.Load<Rgba32>(projected);
        Assert.Equal(new Rgba32(71, 95, 34, 255), image[61, 0]);
        Assert.Equal(new Rgba32(0, 0, 0, 0), image[61, 127]);

        var nativeIndex = native.state.OverlayTextureIndex;
        Assert.NotEqual(localIndex, nativeIndex);
        var nativeLayer = document.Textures[nativeIndex];
        var nativeBase = document.Textures[Assert.IsType<int>(native.material.TextureIndex)];
        Assert.Equal(0x2576DEECu, nativeLayer.NativeChecksum);
        Assert.Equal(0xE9CFE4BEu, nativeBase.NativeChecksum);
        var nativePng = Assert.IsType<byte[]>(nativeLayer.PngBytes);
        using var nativeImage = Image.Load<Rgba32>(nativePng);
        using var nativeBaseImage = Image.Load<Rgba32>(Assert.IsType<byte[]>(nativeBase.PngBytes));
        Assert.Equal(new Rgba32(143, 139, 134, 255), nativeImage[16, 16]);
        Assert.Equal(new Rgba32(103, 111, 73, 255), nativeBaseImage[108, 1]);

        var slots = materials.Select(item => item.index).ToHashSet();
        var draws = document.Meshes.SelectMany(mesh => mesh.Primitives).Where(mesh => slots.Contains(mesh.MaterialIndex)).ToArray();
        Assert.Equal(16, draws.Length);
        Assert.Equal(1338, draws.Sum(draw => draw.TriangleCount));
        Assert.All(draws, draw => Assert.Equal(draw.Vertices.Length, Assert.IsType<System.Numerics.Vector2[]>(draw.SecondaryTexCoords).Length));
        Assert.Contains(draws.SelectMany(draw => draw.Vertices), vertex => MathF.Abs(vertex.Color.W - 147f / 255f) < 0.0001f);
        var nativeDraw = Assert.Single(draws, draw => draw.MaterialIndex == native.index);
        Assert.Equal(new[] { 0f, 1f }, nativeDraw.Vertices.Select(vertex => vertex.Color.W).Distinct().Order());

        var (glb, _) = new GltfModelExporter().BuildGlbBytes(document);
        using var stream = new MemoryStream(Assert.IsType<byte[]>(glb), writable: false);
        var exported = ModelRoot.ReadGLB(stream);
        var exportedSlots = exported.LogicalMaterials.Where(material => material.Extras?[WiiGxOverlayExport.MaterialKey] is not null).ToArray();
        Assert.Equal(7, exportedSlots.Length);
        Assert.All(exportedSlots, material => Assert.Equal(AlphaMode.OPAQUE, material.Alpha));
        var nativeGlb = Assert.Single(exportedSlots, material => material.Name == $"mat_{nativeAlphaMaterial:X8}");
        var nativeGlbIndex = OverlayIndex(nativeGlb);
        var greenGlbIndex = Assert.Single(exportedSlots.Where(material => material != nativeGlb).Select(OverlayIndex).Distinct());
        Assert.NotEqual(nativeGlbIndex, greenGlbIndex);
        Assert.True(exported.LogicalTextures[nativeGlbIndex].PrimaryImage.Content.Content.Span.SequenceEqual(nativePng));
        Assert.True(exported.LogicalTextures[greenGlbIndex].PrimaryImage.Content.Content.Span.SequenceEqual(projected));
        Assert.Equal(16, exported.LogicalMeshes.SelectMany(mesh => mesh.Primitives).Count(primitive =>
            primitive.Material?.Extras?[WiiGxOverlayExport.MaterialKey] is not null && primitive.GetVertexAccessor("TEXCOORD_1") is not null));

        using var payload = new MemoryStream();
        BlendPackageWriter.Write(document, payload, "mp08.blend");
        payload.Position = 0;
        using var package = new ZipArchive(payload, ZipArchiveMode.Read);
        using var manifest = JsonDocument.Parse(package.GetEntry("manifest.json")!.Open());
        AssertBlenderLayer(package, manifest.RootElement, greenMaterials[0].index, localIndex, 128);
        AssertBlenderLayer(package, manifest.RootElement, native.index, nativeIndex, 64);
    }

    private static int OverlayIndex(Material material) => material.Extras![WiiGxOverlayExport.MaterialKey]!["overlayTexture"]!.GetValue<int>();

    private static void AssertBlenderLayer(ZipArchive package, JsonElement manifest, int materialIndex, int textureIndex, int size)
    {
        var material = manifest.GetProperty("Materials")[materialIndex];
        var native = Assert.Single(material.GetProperty("NativeMetadata").EnumerateArray(),
            entry => entry.GetProperty("kind").GetString() == "wii_gx_overlay");
        Assert.Equal(textureIndex, native.GetProperty("overlayTexture").GetInt32());
        Assert.NotEqual(textureIndex, material.GetProperty("TextureIndex").GetInt32());
        var entryPath = manifest.GetProperty("Textures")[textureIndex].GetProperty("RgbaPath").GetString();
        Assert.Equal(size * size * 4, package.GetEntry(entryPath!)!.Length);
    }
}
