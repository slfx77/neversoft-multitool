using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Texture.Nds;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Turns a decoded DS display list into a <see cref="ModelDocument" />: one mesh
///     per render state, with vertex colours, UVs and — where the model's texture
///     bank can be identified — the texture image itself.
///     Two conversions happen here rather than in the interpreter, which stays in
///     native console space. The DS models are Z-up and glTF is Y-up, so positions
///     rotate by (x, y, z) -> (x, z, -y); that is a rotation, not a mirror, so
///     triangle winding is preserved. And texcoords arrive in TEXELS, which become
///     UVs by dividing by the size the material's own TEXIMAGE_PARAM declares —
///     values outside 0..1 are ordinary tiling (a road surface repeats ~15 times),
///     which is why the wrap mode has to be carried across too.
/// </summary>
internal static class NdsGeometryWriter
{
    public static void PopulateNdsGeometry(
        ModelDocument document,
        NdsGeometryFile file,
        IReadOnlyList<NdsGeometryGroup> groups,
        NdsTextureSource? textures = null,
        NdsSkinAssignment? skin = null,
        string namePrefix = "",
        string resourceNamePrefix = "",
        NativeRenderMetadata? primitiveMetadata = null)
    {
        var level = document.NativeSource as NdsLevelNativeSource;
        int? displayList = level is null ? null : level.DisplayListCount++;
        var index = 0;
        foreach (var group in groups)
        {
            if (group.Indices.Count == 0)
            {
                continue;
            }

            var name = $"{namePrefix}mesh_{index:D3}";
            var state = group.Material;
            if (state.TextureIndex >= 0 && state.HasTexture && textures is { OverrideMaterialSlots: true })
                state = state with { TextureIndex = 0, TexImageParam = textures.Bank[0].TexImageParam };
            var material = BuildMaterial(document, group, state, index, textures, resourceNamePrefix);
            var materialIndex = ModelDocumentGeometryAdapter.AddMaterial(document, material);
            if (level is not null)
                level.Surfaces.Add(materialIndex, new NdsLevelSurface(state, group.UsesUnresolvedVertexState,
                    group.PolygonOrdinals is null ? null : displayList));
            if (document.NativeSource is NdsSkaterNativeSource skater)
                skater.Surfaces.Add(materialIndex, new NdsLevelSurface(state, group.UsesUnresolvedVertexState));

            var mesh = new ModelMesh { Name = name };
            var vertices = new List<ModelVertex>();
            var indices = new List<int>();
            var influences = skin != null ? new List<ModelBoneInfluences>() : null;
            var scale = TexCoordScale(state);
            var packedNormals = group.BindNormals is null ? null : new List<int>();
            var normalJoints = packedNormals is not null && skin is not null ? new List<int>() : null;
            var polygonOrdinals = level is not null && group.PolygonOrdinals is not null ? new List<uint>() : null;

            for (var i = 0; i + 2 < group.Indices.Count; i += 3)
            {
                var cornerOffset = vertices.Count;
                var a = group.Vertices[group.Indices[i]];
                var b = group.Vertices[group.Indices[i + 1]];
                var c = group.Vertices[group.Indices[i + 2]];
                if (influences != null)
                {
                    if (skin!.UseLocalPositions)
                    {
                        bool? drawable = skin.DrawableTrianglesByGroup?[group][i / 3];
                        AddLocalSkinnedTriangle(vertices, indices, influences, a, b, c, scale, skin, drawable);
                    }
                    else
                    {
                        ModelDocumentGeometryAdapter.AddSkinnedTriangle(
                            vertices, indices, influences,
                            Convert(a, scale), skin.InfluenceOf(a),
                            Convert(b, scale), skin.InfluenceOf(b),
                            Convert(c, scale), skin.InfluenceOf(c));
                    }
                }
                else
                {
                    ModelDocumentGeometryAdapter.AddTriangle(
                        vertices, indices, Convert(a, scale), Convert(b, scale), Convert(c, scale));
                }

                if (polygonOrdinals is not null && vertices.Count > cornerOffset)
                    polygonOrdinals.Add(group.PolygonOrdinals![i / 3]);

                if (packedNormals is not null && vertices.Count > cornerOffset)
                {
                    for (var corner = 0; corner < 3; corner++)
                    {
                        var normal = group.BindNormals![group.Indices[i + corner]];
                        packedNormals.Add(normal.Packed);
                        if (normalJoints is not null)
                        {
                            // GX keeps the output of NORMAL across a matrix restore. This vertex's
                            // position can already belong to the next joint while its light vector does not.
                            if (!skin!.BoneByProvenance.TryGetValue(normal.MatrixOwner, out var joint))
                                throw new InvalidDataException($"No DS skater selection joint for NORMAL at matrix {normal.MatrixOwner}.");
                            normalJoints.Add(joint);
                        }
                        var vertex = vertices[cornerOffset + corner];
                        vertices[cornerOffset + corner] = vertex with
                        {
                            Normal = normal.DocumentNormal(skin?.UseLocalPositions == true)
                        };
                    }
                }
            }

            var binding = influences == null
                ? null
                : new ModelSkinBinding
                {
                    SkeletonIndex = skin!.SkeletonIndex,
                    Influences = [.. influences]
                };
            var primitive = ModelDocumentGeometryAdapter.AddPrimitive(
                mesh, name, materialIndex, vertices, indices, binding);
            if (primitive is not null && polygonOrdinals is not null)
                primitive.NdsPolygonOrdinals = polygonOrdinals.ToArray();
            if (primitive is not null && packedNormals is not null)
            {
                primitive.NdsNormalWords = packedNormals.ToArray();
                primitive.NdsNormalJoints = normalJoints?.ToArray();
            }
            if (primitive != null && primitiveMetadata != null)
            {
                primitive.NativeMetadata.Add(primitiveMetadata);
            }

            ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
            index++;
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    private static void AddLocalSkinnedTriangle(
        List<ModelVertex> vertices, List<int> indices, List<ModelBoneInfluences> influences,
        NdsVertex a, NdsVertex b, NdsVertex c, Vector2 scale, NdsSkinAssignment skin, bool? drawable)
    {
        // Test the same posed geometry as the static writer. Coordinates in
        // different joint frames may coincide locally yet form a valid triangle
        // after skinning; the ordinary raw-position filter would silently drop it.
        // Animated callers supply the union of bind and all accepted frame
        // selections, so a source triangle hidden only at bind is not lost.
        if (!(drawable ?? IsDrawableTriangle(a, b, c)))
        {
            return;
        }

        var offset = vertices.Count;
        vertices.Add(Convert(a with { Position = a.LocalPosition }, scale));
        vertices.Add(Convert(b with { Position = b.LocalPosition }, scale));
        vertices.Add(Convert(c with { Position = c.LocalPosition }, scale));
        influences.Add(skin.InfluenceOf(a));
        influences.Add(skin.InfluenceOf(b));
        influences.Add(skin.InfluenceOf(c));
        indices.Add(offset);
        indices.Add(offset + 1);
        indices.Add(offset + 2);
    }

    internal static bool IsDrawableTriangle(NdsVertex a, NdsVertex b, NdsVertex c)
    {
        return !ModelDocumentGeometryAdapter.IsDegenerate(
            Convert(a, Vector2.One).Position, Convert(b, Vector2.One).Position, Convert(c, Vector2.One).Position);
    }

    private static RenderMaterial BuildMaterial(
        ModelDocument document,
        NdsGeometryGroup group,
        NdsMaterialKey key,
        int index,
        NdsTextureSource? textures,
        string resourceNamePrefix)
    {
        var alpha = key.Alpha;
        var material = new RenderMaterial
        {
            Name = resourceNamePrefix + MaterialName(key, index),
            // Polygon alpha 0 means "wireframe" on hardware, not invisible; only
            // genuine 1..30 values are translucent.
            BaseColor = new Vector4(1f, 1f, 1f, alpha is > 0 and < 31 ? alpha / 31f : 1f),
            AlphaMode = alpha is > 0 and < 31 ? ModelAlphaMode.Blend : ModelAlphaMode.Opaque,
            DoubleSided = DisplaysBothFaces(key.PolygonAttr)
        };

        var texture = TryAddTexture(
            document, group, key, textures, resourceNamePrefix, out var entry);
        if (texture.HasValue)
        {
            material.TextureIndex = texture.Value;
            if (entry != null && material.AlphaMode == ModelAlphaMode.Opaque)
            {
                // The hardware's per-texel transparency lives in the BANK record,
                // not the model's blank TEXIMAGE_PARAM sites (the runtime patches
                // the whole word in, colour-0 bit included) — so the material has
                // to consult the bound entry. Colour-0 holes and Direct16's 1-bit
                // alpha are binary: MASK. A3I5/A5I3 carry graduated alpha: BLEND.
                // Without this the key colour parked in palette slot 0 (magenta,
                // green — its value is dead data on hardware) rendered opaque.
                if (entry.Format is NdsTextureFormat.A3I5 or NdsTextureFormat.A5I3)
                {
                    material.AlphaMode = ModelAlphaMode.Blend;
                }
                else if (entry.Color0Transparent || entry.Format == NdsTextureFormat.Direct16)
                {
                    material.AlphaMode = ModelAlphaMode.Mask;
                    material.AlphaCutoff = 0.5f;
                }
            }
        }

        return material;
    }

    /// <summary>
    ///     Decodes and embeds the bank record the sub-object names. Paletted DS
    ///     formats key transparency on colour 0, so a decoded texture can carry real
    ///     holes; those export as a mask rather than blending, matching the hardware
    ///     which discards rather than blends them.
    /// </summary>
    private static int? TryAddTexture(
        ModelDocument document,
        NdsGeometryGroup group,
        NdsMaterialKey key,
        NdsTextureSource? textures,
        string resourceNamePrefix,
        out NdsTextureEntry? boundEntry)
    {
        boundEntry = null;
        if (textures == null || !key.HasTexture || key.TextureIndex < 0)
        {
            return null;
        }

        if (key.TextureIndex >= textures.Bank.Count)
        {
            return null;
        }

        var entry = textures.Bank[key.TextureIndex];
        boundEntry = entry;
        if (entry.Format == NdsTextureFormat.Compressed4X4)
        {
            return null;
        }

        var texels = textures.ReadTexels(entry.PixelId);
        if (texels == null || texels.Length < entry.PixelBytes)
        {
            return null;
        }

        var stored = entry;
        if (entry.Format == NdsTextureFormat.Palette16 && entry.PixelBytes < entry.Width * entry.Height / 2)
        {
            int rows = entry.PixelBytes / (entry.Width / 2);
            if (!SamplesStoredRows(group, key, entry, rows))
                return null;
            stored = entry with { Height = rows };
        }

        byte[] rgba;
        try
        {
            rgba = NdsTextureDecoder.DecodeGx(stored, texels);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        // The decoder y-flips the bottom-up art into upright PNGs; flip it BACK
        // for embedding so the mesh can keep its UVs in the hardware's own texel
        // space. Sampling then matches the console exactly — floor semantics,
        // integer-texel island borders, tiling and mirroring included — where a
        // UV-side V flip is one texel row off at every authored border.
        FlipRows(rgba, stored.Width, stored.Height);
        if (stored.Height != entry.Height)
            Array.Resize(ref rgba, entry.Width * entry.Height * 4);

        return ModelDocumentGeometryAdapter.AddTexture(
            document,
            $"{resourceNamePrefix}tex_{entry.PixelId:x8}",
            ImageWriter.WritePngToMemory(entry.Width, entry.Height, rgba),
            entry.PixelId,
            Wrap(key.RepeatS, key.MirrorS),
            Wrap(key.RepeatT, key.MirrorT),
            resourceNamePrefix.Length > 0,
            true,
            resourceNamePrefix.Length > 0);
    }

    private static bool SamplesStoredRows(NdsGeometryGroup group, NdsMaterialKey key, NdsTextureEntry entry, int rows)
    {
        // A triangle interpolates between the vertex coordinates. With ordinary
        // nearest sampling and no wrap boundary within that range, it cannot
        // reach the uninitialized tail of this short GX upload.
        if (group.UsesUnresolvedVertexState || key.TextureWidth != entry.Width || key.TextureHeight != entry.Height ||
            key.TextureFormat != entry.Format || rows * (entry.Width / 2) != entry.PixelBytes)
            return false;

        return group.Indices.All(index =>
        {
            var uv = group.Vertices[index].TexCoord;
            return uv.X >= 0 && uv.X < entry.Width && uv.Y >= 0 && uv.Y < rows;
        });
    }

    private static void FlipRows(byte[] rgba, int width, int height)
    {
        var stride = width * 4;
        Span<byte> swap = stackalloc byte[4096];
        var row = swap[..Math.Min(stride, swap.Length)];
        for (var y = 0; y < height / 2; y++)
        {
            var top = rgba.AsSpan(y * stride, stride);
            var bottom = rgba.AsSpan((height - 1 - y) * stride, stride);
            for (var x = 0; x < stride; x += row.Length)
            {
                var chunk = Math.Min(row.Length, stride - x);
                top.Slice(x, chunk).CopyTo(row);
                bottom.Slice(x, chunk).CopyTo(top.Slice(x, chunk));
                row[..chunk].CopyTo(bottom.Slice(x, chunk));
            }
        }
    }

    /// <summary>GX flip only mirrors while repeat is on; without repeat the edge clamps.</summary>
    private static ModelTextureWrap Wrap(bool repeat, bool mirror)
    {
        if (!repeat)
        {
            return ModelTextureWrap.ClampToEdge;
        }

        return mirror ? ModelTextureWrap.MirroredRepeat : ModelTextureWrap.Repeat;
    }

    private static string MaterialName(NdsMaterialKey key, int index)
    {
        if (!key.HasTexture)
        {
            return $"mat_{index:D3}_untextured";
        }

        var slot = key.TextureIndex >= 0 ? $"tex{key.TextureIndex:D3}" : "texUnbound";
        return $"mat_{index:D3}_{slot}_{key.TextureFormat}_{key.TextureWidth}x{key.TextureHeight}";
    }

    /// <summary>POLYGON_ATTR bits 6-7: 0 none, 1 back, 2 front, 3 both.</summary>
    private static bool DisplaysBothFaces(uint polygonAttr)
    {
        return ((polygonAttr >> 6) & 3) == 3;
    }

    internal static Vector2 TexCoordScale(NdsMaterialKey key)
    {
        return key.HasTexture
            ? new Vector2(1f / key.TextureWidth, 1f / key.TextureHeight)
            : Vector2.One;
    }

    internal static ModelVertex Convert(NdsVertex vertex, Vector2 scale)
    {
        var p = vertex.Position;
        // UVs stay in the hardware's own coordinate space (raw texels / size).
        // The art is stored bottom-up, but the flip lives in the EMBEDDED image
        // (TryAddTexture re-flips the decoder's upright rows) rather than here:
        // a "v = 1 - t/h" UV flip is exact only at texel CENTRES, and DS
        // coordinates are 12.4 texels sampled by floor, with island borders
        // authored at exact integers — flipping V put every such border one
        // texel row off and drew seams down the atlas boundaries.
        return new ModelVertex(
            new Vector3(p.X, p.Z, -p.Y),
            Vector3.UnitY,
            vertex.Color,
            vertex.TexCoord * scale);
    }
}
