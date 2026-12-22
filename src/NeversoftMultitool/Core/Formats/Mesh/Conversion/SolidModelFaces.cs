// SPDX-License-Identifier: 0BSD

using System.Numerics;
using Slfx77.Multitool.Core.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Makes the faces of a placed model solid when they only show the opaque part of a picture that is mixed in, and cut-outs
///     when what they show is opaque with clear corners, like a tyre.
/// </summary>
/// <remarks>
///     One picture of a car holds its paint and its glass, and the game mixes all of it by its alpha. Where that is full, the game
///     draws a solid face that hides what lies behind. A viewer draws a mixed material after everything solid and without depth,
///     so the road's own layers covered the wheels. Not for a level: its layers lie exactly on other surfaces.
/// </remarks>
internal static class SolidModelFaces
{
    private const byte FullAlpha = 250;
    private const byte NoAlpha = 8;
    private const float FullCorner = 0.99f;

    // Tyres and iron chairs show at most 0.26 of soft edge; glass and the shadow under a car show 0.95 and more.
    private const float MostSoftEdge = 0.3f;

    /// <summary>Splits the meshes from an index onward.</summary>
    /// <param name="document">The document.</param>
    /// <param name="firstMesh">The first mesh of the model.</param>
    internal static void Split(ModelDocument document, int firstMesh)
    {
        var pictures = new Dictionary<int, Picture?>();
        var copies = new Dictionary<(int Material, ModelAlphaMode Mode), int>();
        foreach (var mesh in document.Meshes.Skip(firstMesh))
        {
            for (var i = mesh.Primitives.Count - 1; i >= 0; i--)
            {
                var primitive = mesh.Primitives[i];
                var material = document.Materials[primitive.MaterialIndex];
                if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.Skin is not null ||
                    material.AlphaMode != ModelAlphaMode.Blend || material.BaseColor.W < FullCorner || material.TextureIndex is not { } texture)
                {
                    continue;
                }

                if (!pictures.TryGetValue(texture, out var picture))
                {
                    pictures[texture] = picture = Picture.Read(document.Textures[texture]);
                }

                if (picture is null)
                {
                    continue;
                }

                var faces = new Dictionary<ModelAlphaMode, List<int>>
                {
                    [ModelAlphaMode.Opaque] = [], [ModelAlphaMode.Mask] = [], [ModelAlphaMode.Blend] = []
                };
                for (var corner = 0; corner + 2 < primitive.Indices.Length; corner += 3)
                {
                    var face = primitive.Indices.AsSpan(corner, 3);
                    faces[Classify(primitive.Vertices, face, picture)].AddRange(face);
                }

                if (faces[ModelAlphaMode.Blend].Count == primitive.Indices.Length)
                {
                    continue;
                }

                mesh.Primitives.RemoveAt(i);
                mesh.Primitives.InsertRange(i, faces.Where(static part => part.Value.Count > 0)
                    .Select(part => With(primitive, MaterialFor(primitive.MaterialIndex, part.Key), part.Value)));
            }
        }

        int MaterialFor(int material, ModelAlphaMode mode)
        {
            if (mode == ModelAlphaMode.Blend)
            {
                return material;
            }

            if (!copies.TryGetValue((material, mode), out var index))
            {
                var source = document.Materials[material];
                var copy = source.WithTextureIndex(source.TextureIndex);
                copy.AlphaMode = mode;
                copy.AlphaCutoff = 0.5f;
                copies[(material, mode)] = index = ModelDocumentGeometryAdapter.AddMaterial(document, copy);
            }

            return index;
        }
    }

    private static ModelPrimitive With(ModelPrimitive source, int material, List<int> indices)
    {
        // Only the corners in use, in their order.
        var kept = indices.Distinct().Order().ToArray();
        var places = kept.Select(static (index, place) => (index, place)).ToDictionary(static pair => pair.index, static pair => pair.place);
        var part = new ModelPrimitive
        {
            Name = source.Name,
            MaterialIndex = material,
            Vertices = Array.ConvertAll(kept, index => source.Vertices[index]),
            SecondaryTexCoords = source.SecondaryTexCoords is { } second ? Array.ConvertAll(kept, index => second[index]) : null,
            Indices = [.. indices.Select(index => places[index])]
        };
        part.NativeMetadata.AddRange(source.NativeMetadata);
        return part;
    }

    private static ModelAlphaMode Classify(ModelVertex[] vertices, ReadOnlySpan<int> face, Picture picture)
    {
        var (a, b, c) = (vertices[face[0]], vertices[face[1]], vertices[face[2]]);
        return a.Color.W >= FullCorner && b.Color.W >= FullCorner && c.Color.W >= FullCorner
            ? picture.Classify(a.TexCoord, b.TexCoord, c.TexCoord)
            : ModelAlphaMode.Blend;
    }

    /// <summary>The alpha of a picture.</summary>
    private sealed class Picture(int width, int height, byte[] alpha, bool repeatsX, bool repeatsY)
    {
        internal static Picture? Read(ModelTexture texture)
        {
            if (texture.PngBytes is not { } png || texture.WrapU == ModelTextureWrap.MirroredRepeat ||
                texture.WrapV == ModelTextureWrap.MirroredRepeat)
            {
                return null;
            }

            using var image = Image.Load<Rgba32>(png);
            var pixels = new Rgba32[image.Width * image.Height];
            image.CopyPixelDataTo(pixels);
            return new Picture(image.Width, image.Height, Array.ConvertAll(pixels, static pixel => pixel.A),
                texture.WrapU == ModelTextureWrap.Repeat, texture.WrapV == ModelTextureWrap.Repeat);
        }

        /// <summary>How to draw a triangle, from the texels whose centres are in it and those that its corners lie on.</summary>
        internal ModelAlphaMode Classify(Vector2 a, Vector2 b, Vector2 c)
        {
            var size = new Vector2(width, height);
            (a, b, c) = (a * size, b * size, c * size);
            var low = Vector2.Min(a, Vector2.Min(b, c));
            var high = Vector2.Max(a, Vector2.Max(b, c));
            if (!(high.X - low.X <= 4 * width) || !(high.Y - low.Y <= 4 * height))
            {
                return Array.TrueForAll(alpha, static texel => texel >= FullAlpha) ? ModelAlphaMode.Opaque : ModelAlphaMode.Blend;
            }

            var isOpaque = IsOpaqueAt(a) && IsOpaqueAt(b) && IsOpaqueAt(c) && IsOpaqueAt((a + b + c) / 3f);
            var (full, soft, all) = (0, 0, 0);
            var area = Cross(b - a, c - a);
            for (var y = (int)MathF.Floor(low.Y); y <= (int)MathF.Floor(high.Y); y++)
            {
                for (var x = (int)MathF.Floor(low.X); x <= (int)MathF.Floor(high.X); x++)
                {
                    var centre = new Vector2(x + 0.5f, y + 0.5f);
                    if (Cross(b - a, centre - a) * area >= 0f && Cross(c - b, centre - b) * area >= 0f &&
                        Cross(a - c, centre - c) * area >= 0f && area != 0f)
                    {
                        var texel = AlphaAt(x, y);
                        all++;
                        full += texel >= FullAlpha ? 1 : 0;
                        soft += texel is > NoAlpha and < FullAlpha ? 1 : 0;
                    }
                }
            }

            if (isOpaque && full == all)
            {
                return ModelAlphaMode.Opaque;
            }

            return full > soft && soft <= MostSoftEdge * all ? ModelAlphaMode.Mask : ModelAlphaMode.Blend;
        }

        // A corner on the line between two texels belongs to both; the inner one decides through the centre of the face.
        private bool IsOpaqueAt(Vector2 place)
        {
            var x = (int)MathF.Floor(place.X);
            var y = (int)MathF.Floor(place.Y);
            return IsOpaque(x, y) || (place.X - x < 0.02f && IsOpaque(x - 1, y)) || (place.Y - y < 0.02f && IsOpaque(x, y - 1));
        }

        private bool IsOpaque(int x, int y) => AlphaAt(x, y) >= FullAlpha;

        private byte AlphaAt(int x, int y) => alpha[Index(y, height, repeatsY) * width + Index(x, width, repeatsX)];

        private static int Index(int texel, int size, bool repeats) =>
            repeats ? ((texel % size) + size) % size : Math.Clamp(texel, 0, size - 1);

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    }
}
