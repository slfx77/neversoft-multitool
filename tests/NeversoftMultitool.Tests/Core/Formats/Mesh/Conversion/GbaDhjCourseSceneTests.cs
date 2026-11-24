// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GbaDhjCourseSceneTests(TestPaths paths)
{
    [CorpusFact]
    public void NormalCoursePreservesIndexedFacesPaletteAndCutoutPagesForBothWriters()
    {
        var path = paths.FindSampleFile("Tony Hawk's Downhill Jam (2006-10-24, GBA - Final)", "Tony Hawk's Downhill Jam (USA).gba");
        Assert.SkipWhen(path is null, "The original GBA Downhill Jam cartridge is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var archive = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(path));
        using var owner = archive.FileSystem;
        var entry = Assert.Single(archive.Entries, e => e.FullName == "levels/00_course.lvl.gba");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new ArchiveAssetSource(archive, entry), SourceKind = ModelSourceKind.GbaLevel,
            FileName = entry.Name, OutputStem = "course_00", CancellationToken = token
        });
        var course = Assert.IsType<GbaDhjCourseNativeSource>(document.NativeSource).Course;
        Assert.Equal(14_180, document.TriangleCount);
        Assert.Equal("Course 00", Assert.Single(document.Nodes).Name);
        Assert.True(GbaLevelSceneAdapter.TryAdaptForInspection(document, entry.FullName, out var scene, out var reason, token, []), reason);
        Assert.True(GbaLevelSceneAdapter.TryAdapt(document, entry.FullName, out var renderScene, out reason, token), reason);
        SceneValidation.Validate(renderScene, token);
        var primitives = Assert.Single(scene.Meshes).Primitives;
        var renderPrimitives = Assert.Single(renderScene.Meshes).Primitives;
        Assert.Equal(primitives.Count, renderPrimitives.Count);
        Assert.Equal(82, primitives.Count);
        Assert.Equal(11, scene.Images.Count);
        Assert.All(scene.Samplers, sampler => Assert.Equal(
            new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat, SceneTextureFilter.Nearest, SceneTextureFilter.Nearest), sampler));

        var rom = File.ReadAllBytes(path);
        var points = GbaDhjCourse.ReadVertices(rom, course).Select(GbaDhjCourseGeometryWriter.ToGlb).ToArray();
        var faces = GbaDhjCourse.ReadFaces(rom, course).Where(f =>
            !ModelDocumentGeometryAdapter.IsDegenerate(points[f.V0], points[f.V1], points[f.V2]));
        var byMaterial = faces.ToLookup(f => f.IsFlatColour ? (true, f.PaletteIndex) : (false, f.TexturePage));
        for (var i = 0; i < primitives.Count; i++)
        {
            var primitive = primitives[i];
            var rendered = renderPrimitives[i];
            Assert.Null(rendered.PointIndices);
            Assert.Equal(primitive.MaterialIndex, rendered.MaterialIndex);
            Assert.True(primitive.Indices.SequenceEqual(rendered.Indices));
            Assert.True(primitive.Vertices.SequenceEqual(rendered.Vertices));
            var material = scene.Materials[primitive.MaterialIndex!.Value];
            using var data = JsonDocument.Parse(material.ExtrasJson!);
            var flat = data.RootElement.TryGetProperty("paletteIndex", out var color);
            var index = flat ? color.GetInt32() : data.RootElement.GetProperty("texturePage").GetInt32();
            var authored = byMaterial[(flat, index)];
            var pointIds = Assert.IsType<ScenePointIndices>(primitive.PointIndices);
            Assert.Equal(11_761, pointIds.PointCount);
            Assert.Equal(authored.SelectMany(f => new int[] { f.V0, f.V1, f.V2 }), primitive.Indices.Select(i => pointIds.Values[i]));
            Assert.Equal(flat ? SceneAlphaMode.Opaque : SceneAlphaMode.Mask, material.AlphaMode);
            if (!flat)
            {
                var page = GbaDhjCourse.ReadTexturePage(rom, course, index);
                using var image = Image.Load<Rgba32>(scene.Images[material.Texture!.Value.ImageIndex].LegacyContent);
                Assert.Equal((page.Width, page.Height), (image.Width, image.Height));
                var pixels = new byte[page.Rgba.Length];
                image.CopyPixelDataTo(pixels);
                Assert.Equal(page.Rgba, pixels);
            }
        }

        // None of Course 00's retail texels is keyed. Exercise a stored zero index explicitly;
        // an identical BGR555 value in another slot must stay opaque. Page zero samples every second texel.
        var texture = new byte[GbaDhjCourse.TextureHeaderSize + GbaDhjCourse.TexturePageSize];
        BinaryPrimitives.WriteUInt16LittleEndian(texture.AsSpan(8), 0x7C1F);
        BinaryPrimitives.WriteUInt16LittleEndian(texture.AsSpan(10), 0x7C1F);
        texture[GbaDhjCourse.TextureHeaderSize + 2] = 1;
        var keyed = GbaDhjCourse.ReadTexturePage(texture, course with { TextureOffset = 0, TexturePageCount = 1 }, 0);
        Assert.Equal((64, 64), (keyed.Width, keyed.Height));
        Assert.Equal(new byte[] { 255, 0, 255, 0, 255, 0, 255, 255 }, keyed.Rgba[..8]);

        var blend = BlendPackageManifest.FromDocument(document, "course_00.blend");
        Assert.All(blend.Textures, t => Assert.True(t.NearestFilter));
        var blendFlat = Assert.Single(blend.Materials, m => m.Name.EndsWith("_palette_122", StringComparison.Ordinal));
        var palette = GbaDhjCourse.ReadPaletteRgba(rom, course);
        for (var channel = 0; channel < 3; channel++)
        {
            var linear = blendFlat.BaseColor[channel];
            var display = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
            Assert.Equal(palette[122 * 4 + channel], (byte)MathF.Round(255 * display));
        }
        Assert.Equal(122, Assert.Single(blendFlat.NativeMetadata)["paletteIndex"]);
        var (bytes, triangleCount) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        Assert.Equal(document.TriangleCount, triangleCount);
        using var glb = JsonDocument.Parse(bytes.AsMemory(20, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12))));
        var materials = glb.RootElement.GetProperty("materials").EnumerateArray();
        var glbFlat = Assert.Single(materials, m => m.GetProperty("name").GetString() == blendFlat.Name);
        Assert.Equal(122, glbFlat.GetProperty("extras").GetProperty("neversoftGbaDhjCourseMaterial").GetProperty("paletteIndex").GetInt32());
    }
}
