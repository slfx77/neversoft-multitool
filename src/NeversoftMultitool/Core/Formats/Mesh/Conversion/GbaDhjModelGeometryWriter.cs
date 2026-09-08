using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Converts a Downhill Jam GBA rider to the common model document.  Raw
///     vertices occupy 13 independent rigid-part spaces, so this writer requires
///     a decoded <c>0x50</c>-byte pose frame and applies the same X/Y/Z rotation
///     sequence as the game's ARM renderer before emitting any triangles.
///     <para>
///         The palette/ramp binding remains unknown. Each authored face group
///         therefore receives an unlit debug colour; the source face byte remains available from
///         <see cref="GbaDhjModel.Face" /> and is not presented as RGB.
///     </para>
///     <para>
///         <b>UVs are exported without an image.</b> Each vertex carries a real
///         texture coordinate (<see cref="GbaDhjModel.Vertex.U" />/
///         <see cref="GbaDhjModel.Vertex.V" />, proven there), and this writer emits it
///         as <c>TEXCOORD_0</c> normalized by <see cref="GbaDhjModel.TexturePageSize" />.
///         The rider's actual texture page has NOT been located in ROM, so nothing is
///         bound to those coordinates and no image is invented: the export carries
///         mapping with no art, and the debug group colours remain the only colour.
///         A glTF validator therefore reports <c>UNUSED_OBJECT</c> INFOs against
///         <c>TEXCOORD_0</c>, which is the correct description of this file.
///     </para>
///     <para>
///         Normals are RECOMPUTED per face here rather than read: the format
///         stores none — the field once taken for one is the texture coordinate above —
///         and the GBA renderer does no lighting, so a flat facet normal is a viewer
///         convenience rather than an authored property.
///     </para>
///     <para>
///         Without morph targets this writes the plain single-pose export.
///         With them, the same base mesh carries one pose clip's records as glTF
///         morph targets — see <see cref="GbaDhjAnimatedModelWriter" />.
///     </para>
/// </summary>
internal static class GbaDhjModelGeometryWriter
{
    /// <summary>Presentation scale chosen to match the existing THPS2 GBA export.</summary>
    internal const float Scale = 2f;

    // High-contrast, colour-blind-friendly-ish debug colours.  These identify the
    // 13 authored groups; they are not claimed to be the game's outfit palette.
    private static readonly Vector4[] GroupColours =
    [
        Rgb(0xE6, 0x8A, 0x8A), Rgb(0x55, 0xA8, 0xE0), Rgb(0x6B, 0xC4, 0x76),
        Rgb(0xE5, 0xB8, 0x4B), Rgb(0xA8, 0x75, 0xD1), Rgb(0x53, 0xC5, 0xB0),
        Rgb(0xE4, 0x79, 0xB7), Rgb(0x9E, 0xA5, 0xAD), Rgb(0xD3, 0x75, 0x4E),
        Rgb(0x72, 0x80, 0xD4), Rgb(0x99, 0xBD, 0x4F), Rgb(0xC4, 0x79, 0x55),
        Rgb(0x58, 0xB5, 0xCB)
    ];

    /// <summary>
    ///     Assembles one pose into a document.  <paramref name="morphTargets" />,
    ///     when supplied, must be expressed as deltas from <paramref name="pose" />
    ///     in SOURCE-VERTEX order; the clip's remaining pose records then ride on
    ///     this same base mesh as glTF morph targets.
    /// </summary>
    internal static ModelDocument Build(
        ReadOnlySpan<byte> rom,
        GbaDhjModel.ModelInfo model,
        GbaDhjModel.PoseFrame pose,
        string name,
        GbaMorphTargets? morphTargets = null)
    {
        var vertices = GbaDhjModel.ReadVertices(rom, model);
        var posedVertices = ApplyPose(vertices, model.VertexCounts, pose);
        var faces = GbaDhjModel.ReadFaces(rom, model);

        // The glTF writer keys a morph delta by the base vertex's (position,
        // normal) pair, so a source vertex has to resolve to exactly one such
        // pair or two corners that move apart would claim the same delta and the
        // mesh would be written un-morphed. Per-face normals break that; an
        // area-summed per-vertex normal restores it. The single-pose export keeps
        // its flat per-face normals unchanged.
        var normals = morphTargets == null ? null : AverageVertexNormals(posedVertices, faces);

        var document = new ModelDocument
        {
            Name = name,
            SourceKind = ModelSourceKind.Generic
        };
        var mesh = new ModelMesh { Name = name };

        // The rider's skin - its page and palette - is the resource paired with
        // the model; with it, a face is either textured or a flat palette colour,
        // as its shade byte says. Without it the authored groups keep their
        // diagnostic colours.
        var skin = GbaDhjSkin.TryRead(rom, model);
        int? pageTexture = null;
        if (skin != null)
        {
            document.Textures.Add(new ModelTexture
            {
                Name = name + "_skin",
                PngBytes = ImageWriter.WritePngToMemory(GbaDhjSkin.PageSize, GbaDhjSkin.PageSize, skin.ToRgba()),
                WrapU = ModelTextureWrap.ClampToEdge,
                WrapV = ModelTextureWrap.ClampToEdge
            });
            pageTexture = document.Textures.Count - 1;
        }

        foreach (var group in faces.GroupBy(face => MaterialKeyOf(face, skin != null))
                     .OrderBy(static group => group.Key))
        {
            var key = group.Key;
            var materialIndex =
                ModelDocumentGeometryAdapter.AddMaterial(document, MaterialFor(name, key, skin, pageTexture));

            var primitiveVertices = new List<ModelVertex>();
            var indices = new List<int>();
            var sources = morphTargets == null ? null : new List<int>();
            foreach (var face in group)
            {
                var a = ToGlb(posedVertices[face.V0]);
                var b = ToGlb(posedVertices[face.V1]);
                var c = ToGlb(posedVertices[face.V2]);
                var normal = Vector3.Cross(b - a, c - a);
                normal = normal.LengthSquared() < 1e-12f
                    ? Vector3.UnitY
                    : Vector3.Normalize(normal);

                var before = primitiveVertices.Count;
                ModelDocumentGeometryAdapter.AddTriangle(
                    primitiveVertices,
                    indices,
                    new ModelVertex(a, normals == null ? normal : normals[face.V0], Vector4.One,
                        TexCoord(vertices[face.V0])),
                    new ModelVertex(b, normals == null ? normal : normals[face.V1], Vector4.One,
                        TexCoord(vertices[face.V1])),
                    new ModelVertex(c, normals == null ? normal : normals[face.V2], Vector4.One,
                        TexCoord(vertices[face.V2])));

                // A degenerate triangle the adapter dropped emits no corners, so
                // it must contribute no source indices either.
                if (sources == null || primitiveVertices.Count == before)
                {
                    continue;
                }

                sources.Add(face.V0);
                sources.Add(face.V1);
                sources.Add(face.V2);
            }

            ModelDocumentGeometryAdapter.AddPrimitive(
                mesh, PrimitiveNameOf(key), materialIndex, primitiveVertices, indices,
                morphTargets: sources == null ? null : morphTargets!.ForPrimitive(sources));
        }

        ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        return document;
    }

    /// <summary>
    ///     What a face is drawn with. The face consumer at ROM <c>0x08000C0C</c>
    ///     tests shade-byte bit 7: set means a FLAT colour at palette index
    ///     <c>(b &amp; 0x1F) + (b &amp; 0x40 ? 32 : 0)</c>, clear means textured
    ///     through the vertices' page coordinates, with bit 5 skipping the
    ///     rasterizer's backface test. Without a skin the authored group is the key.
    /// </summary>
    /// <returns>Kind 0 = diagnostic group, 1 = textured (value = double-sided flag), 2 = flat (value = palette index).</returns>
    internal static (int Kind, int Value) MaterialKeyOf(GbaDhjModel.Face face, bool hasSkin)
    {
        if (!hasSkin)
        {
            return (0, face.Group);
        }

        var shade = face.ShadeCode;
        if ((shade & 0x80) != 0)
        {
            return (2, (shade & 0x1F) + ((shade & 0x40) != 0 ? 32 : 0));
        }

        return (1, (shade & 0x20) != 0 ? 1 : 0);
    }

    private static string PrimitiveNameOf((int Kind, int Value) key)
    {
        return key.Kind switch
        {
            0 => $"group_{key.Value:D2}",
            1 => key.Value == 0 ? "skin" : "skin_2s",
            _ => $"flat_{key.Value:D2}"
        };
    }

    private static RenderMaterial MaterialFor(string name, (int Kind, int Value) key, GbaDhjSkin.Skin? skin,
        int? pageTexture)
    {
        switch (key.Kind)
        {
            case 1 when pageTexture != null:
                return new RenderMaterial
                {
                    Name = name + (key.Value == 0 ? "_skin" : "_skin_2s"),
                    TextureIndex = pageTexture.Value,
                    DoubleSided = key.Value != 0,
                    Unlit = true
                };
            case 2 when skin?.OwnedColour(key.Value) is { } colour:
                var (r, g, b) = GbaDhjSkin.ToRgb(colour);
                return new RenderMaterial
                {
                    Name = $"{name}_flat_{key.Value:D2}",
                    BaseColor = Rgb(r, g, b),
                    DoubleSided = true,
                    Unlit = true
                };
            case 2:
                // The index reaches past the 48 colours the skin carries, into a
                // palette bank it does not own. The face is drawn by the game;
                // its colour is not in this file, so none is claimed.
                return new RenderMaterial
                {
                    Name = $"{name}_flat_{key.Value:D2}_unbound",
                    BaseColor = Rgb(0x80, 0x80, 0x80),
                    DoubleSided = true,
                    Unlit = true
                };
            default:
                return new RenderMaterial
                {
                    Name = $"{name}_group_{key.Value:D2}_debug",
                    BaseColor = GroupColours[key.Value % GroupColours.Length],
                    DoubleSided = true,
                    Unlit = true
                };
        }
    }

    /// <summary>
    ///     Assemble the 13 raw rigid-part vertex groups in model space.  This is
    ///     a direct translation of the ARM routine copied from ROM 0x080009DC to
    ///     IWRAM 0x030045BC in the retail US build.  Angles are bytes where 256 is
    ///     one turn; the game uses a 512-scale sine table, represented here with
    ///     floating-point trigonometry before the final export quantization.
    /// </summary>
    internal static Vector3[] ApplyPose(
        IReadOnlyList<GbaDhjModel.Vertex> vertices,
        IReadOnlyList<ushort> vertexCounts,
        GbaDhjModel.PoseFrame pose)
    {
        if (vertexCounts.Count != GbaDhjModel.GroupCount
            || pose.Parts.Length != GbaDhjModel.GroupCount
            || vertexCounts.Sum(static count => count) != vertices.Count)
        {
            throw new InvalidDataException("Downhill Jam model and pose groups do not match");
        }

        var result = new Vector3[vertices.Count];
        var vertexIndex = 0;
        for (var group = 0; group < vertexCounts.Count; group++)
        {
            var part = pose.Parts[group];
            var xAngle = ToRadians(part.RotationX);
            var yAngle = ToRadians(part.RotationY);
            var zAngle = ToRadians(part.RotationZ);
            var sinX = MathF.Sin(xAngle);
            var cosX = MathF.Cos(xAngle);
            var sinY = MathF.Sin(yAngle);
            var cosY = MathF.Cos(yAngle);
            var sinZ = MathF.Sin(zAngle);
            var cosZ = MathF.Cos(zAngle);

            for (var inGroup = 0; inGroup < vertexCounts[group]; inGroup++, vertexIndex++)
            {
                var vertex = vertices[vertexIndex];

                // X stage.
                var y1 = cosX * vertex.Y - sinX * vertex.Z;
                var z1 = sinX * vertex.Y + cosX * vertex.Z;

                // Y stage.  The z sign at zero rotation is intentional: this is
                // the exact handedness conversion performed by the game.
                var x2 = cosY * vertex.X + sinY * z1;
                var z2 = sinY * vertex.X - cosY * z1;

                // Z stage, then the independently-authored rigid-part origin.
                var x3 = cosZ * x2 - sinZ * y1;
                var y3 = cosZ * y1 + sinZ * x2;
                result[vertexIndex] = new Vector3(
                    part.TranslationX + x3,
                    part.TranslationY + y3,
                    -part.TranslationZ + z2);
            }
        }

        return result;
    }

    // Posed source Z runs downward from the board toward the rider's upper body.
    // (x,-z,-y) produces an upright, right-handed GLB and uses the same world
    // scale as the existing THPS2 GBA model conversion.
    internal static Vector3 ToGlb(Vector3 position)
    {
        return new Vector3(position.X * Scale, -position.Z * Scale, -position.Y * Scale);
    }

    /// <summary>
    ///     Area-summed per-source-vertex normals over the posed base mesh, in GLB
    ///     space.  Only used by the animated path; see <see cref="Build" />.
    /// </summary>
    private static Vector3[] AverageVertexNormals(
        Vector3[] posedVertices, GbaDhjModel.Face[] faces)
    {
        var normals = new Vector3[posedVertices.Length];
        foreach (var face in faces)
        {
            var a = ToGlb(posedVertices[face.V0]);
            var normal = Vector3.Cross(
                ToGlb(posedVertices[face.V1]) - a, ToGlb(posedVertices[face.V2]) - a);
            if (normal.LengthSquared() < 1e-12f)
            {
                continue;
            }

            normal = Vector3.Normalize(normal);
            normals[face.V0] += normal;
            normals[face.V1] += normal;
            normals[face.V2] += normal;
        }

        for (var i = 0; i < normals.Length; i++)
        {
            normals[i] = normals[i].LengthSquared() < 1e-12f
                ? Vector3.UnitY
                : Vector3.Normalize(normals[i]);
        }

        return normals;
    }

    /// <summary>
    ///     The vertex's authored texture coordinate, normalized by the page edge.
    ///     Deliberately unclamped: the 30 corpus vertices that index outside the
    ///     page (see <see cref="GbaDhjModel.Vertex" />) export above 1.0 as stored
    ///     rather than being folded into a range the ROM does not assert.
    /// </summary>
    private static Vector2 TexCoord(GbaDhjModel.Vertex vertex)
    {
        return new Vector2(vertex.U / (float)GbaDhjModel.TexturePageSize,
            vertex.V / (float)GbaDhjModel.TexturePageSize);
    }

    private static float ToRadians(byte angle)
    {
        return angle * (2f * MathF.PI / 256f);
    }

    private static Vector4 Rgb(byte red, byte green, byte blue)
    {
        return new Vector4(red / 255f, green / 255f, blue / 255f, 1f);
    }
}
