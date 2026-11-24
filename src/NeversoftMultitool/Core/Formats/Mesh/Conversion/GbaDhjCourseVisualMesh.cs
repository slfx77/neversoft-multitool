// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gba;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Emits the authored indexed playing surface with its original page or palette binding.</summary>
internal static class GbaDhjCourseVisualMesh
{
    internal static void Populate(ModelDocument document, ReadOnlySpan<byte> rom, GbaDhjCourse.CourseInfo course,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var positions = GbaDhjCourse.ReadVertices(rom, course).Select(GbaDhjCourseGeometryWriter.ToGlb).ToArray();
        var faces = GbaDhjCourse.ReadFaces(rom, course);
        var palette = GbaDhjCourse.ReadPaletteRgba(rom, course);
        var mesh = new ModelMesh { Name = document.Name };
        var source = document.NativeSource as GbaDhjCourseNativeSource;
        var groups = faces.GroupBy(f => (Flat: f.IsFlatColour, Index: f.IsFlatColour ? f.PaletteIndex : f.TexturePage))
            .OrderBy(g => g.Key.Flat).ThenBy(g => g.Key.Index);
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            var (flat, index) = group.Key;
            var material = flat ? FlatMaterial(document.Name, palette, index) : PageMaterial(document, rom, course, index);
            if (source is not null)
            {
                var dataOffset = flat ? course.TextureOffset + 8 + 2 * index :
                    course.TextureOffset + GbaDhjCourse.TextureHeaderSize + GbaDhjCourse.TexturePageSize * index;
                ushort? color = flat ? BinaryPrimitives.ReadUInt16LittleEndian(rom[dataOffset..]) : null;
                material.NativeMetadata.Add(new GbaDhjCourseMaterialMetadata(course.Index, flat, index, dataOffset, color,
                    group.Select(f => (uint)f.Material).Distinct().Order().ToArray()));
            }
            var materialIndex = ModelDocumentGeometryAdapter.AddMaterial(document, material);
            var divisor = index == 0 && !flat ? GbaDhjCourse.PageZeroDimension : GbaDhjCourse.TexturePageDimension;
            var vertices = new List<ModelVertex>();
            var indices = new List<int>();
            List<int>? sourcePoints = source is null ? null : [];
            var corners = new Dictionary<(ushort Point, ushort Uv, Vector3 Normal), int>();
            foreach (var face in group)
            {
                token.ThrowIfCancellationRequested();
                var a = positions[face.V0];
                var b = positions[face.V1];
                var c = positions[face.V2];
                if (ModelDocumentGeometryAdapter.IsDegenerate(a, b, c)) continue;
                var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                AddCorner(face.V0, face.Uv0, normal);
                AddCorner(face.V1, face.Uv1, normal);
                AddCorner(face.V2, face.Uv2, normal);
            }
            var primitiveName = flat ? $"flat_palette_{index:D3}" : $"texture_page_{index:D2}";
            var primitive = ModelDocumentGeometryAdapter.AddPrimitive(mesh, primitiveName, materialIndex, vertices, indices);
            if (primitive is not null && source is not null && sourcePoints is not null)
                source.Points.Add(primitive, new ScenePointIndices(positions.Length, sourcePoints, sourceDomainId: "course-vertices"));

            void AddCorner(ushort point, ushort packedUv, Vector3 normal)
            {
                var key = (point, packedUv, normal);
                if (!corners.TryGetValue(key, out var indexInPrimitive))
                {
                    var uv = new Vector2((packedUv & 255) / (float)divisor, (packedUv >> 8) / (float)divisor);
                    indexInPrimitive = vertices.Count;
                    corners.Add(key, indexInPrimitive);
                    vertices.Add(new ModelVertex(positions[point], normal, Vector4.One, uv));
                    sourcePoints?.Add(point);
                }
                indices.Add(indexInPrimitive);
            }
        }
        ModelDocumentGeometryAdapter.AddMeshNode(document, document.Name, mesh);
    }

    private static RenderMaterial PageMaterial(ModelDocument document, ReadOnlySpan<byte> rom, GbaDhjCourse.CourseInfo course, int index)
    {
        var page = GbaDhjCourse.ReadTexturePage(rom, course, index);
        var name = $"{document.Name}_page_{index:D2}";
        var texture = ModelDocumentGeometryAdapter.AddTexture(document, name,
            ImageWriter.WritePngToMemory(page.Width, page.Height, page.Rgba),
            wrapU: ModelTextureWrap.Repeat, wrapV: ModelTextureWrap.Repeat, nearestFilter: true);
        return new RenderMaterial { Name = name, TextureIndex = texture, AlphaMode = ModelAlphaMode.Mask };
    }

    private static RenderMaterial FlatMaterial(string name, byte[] palette, int index)
    {
        if ((uint)index >= GbaDhjCourse.PaletteColourCount)
            throw new InvalidDataException("Downhill Jam flat face selects an absent palette colour.");
        var at = index * 4;
        // Material factors use linear light. The same BGR555 colour in an sRGB page must display identically.
        return new RenderMaterial
        {
            Name = $"{name}_palette_{index:D3}",
            BaseColor = new Vector4(Linear(palette[at]), Linear(palette[at + 1]), Linear(palette[at + 2]), 1f)
        };
    }

    private static float Linear(byte value)
    {
        var sample = value / 255f;
        return sample <= 0.04045f ? sample / 12.92f : MathF.Pow((sample + 0.055f) / 1.055f, 2.4f);
    }
}

internal sealed record GbaDhjCourseNativeSource(GbaDhjCourse.CourseInfo Course) : ModelNativeSource(ModelSourceKind.GbaLevel)
{
    internal Dictionary<ModelPrimitive, ScenePointIndices> Points { get; } = [];
    internal GbaDhjCourseGalleryFrame? GalleryFrame { get; init; }
}

internal sealed record GbaDhjCourseMaterialMetadata(int Course, bool Flat, int Index, int DataOffset,
    ushort? PaletteWord, uint[] MaterialWords) : NativeRenderMetadata("gba_dhj_course_material");
