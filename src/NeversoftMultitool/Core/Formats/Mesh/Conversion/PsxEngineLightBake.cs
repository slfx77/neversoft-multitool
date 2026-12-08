// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Bakes a PS1 lit face the way <c>M3dAsm_ProcessPolys</c> draws it: each corner's AUTHORED colour multiplied
///     by the light <c>M3dAsm_GetDynamicLighting</c> stored for the normal that corner uses
///     (<see cref="PsxEngineLight" />). The result is the ordinary packet colour, so a lit face needs no shader state
///     of its own.
///     Face flag 0x0004 makes a face lit. Flag 0x0008 chooses the normal: set, each corner uses its own vertex
///     normal (the first normals of a mesh belong to its vertices, by vertex index) and the face is drawn
///     Gouraud-shaded; clear, every corner uses the face normal, so the face keeps one colour per authored colour.
/// </summary>
internal static class PsxEngineLightBake
{
    private const ushort LitFlag = 0x0004;
    private const ushort CornerNormalsFlag = 0x0008;

    /// <summary>The PS1 GPU modulates texels with 128 as neutral.</summary>
    private const float TexturedNeutral = 128f;

    /// <summary>Untextured PS1 primitives carry display RGB, where 255 is full.</summary>
    private const float UntexturedFull = 255f;

    /// <summary>Whether the engine draws this face lit.</summary>
    /// <param name="face">The source face.</param>
    /// <returns>True when face flag 0x0004 is set.</returns>
    internal static bool IsLit(PsxFace face)
    {
        return (face.Flags & LitFlag) != 0;
    }

    /// <summary>Whether a lit face lights each corner from its own vertex normal, so its corners can differ.</summary>
    /// <param name="face">The source face.</param>
    /// <returns>True when face flag 0x0008 is set.</returns>
    internal static bool UsesCornerNormals(PsxFace face)
    {
        return (face.Flags & CornerNormalsFlag) != 0;
    }

    /// <summary>Lights every corner of a lit face of a static item.</summary>
    /// <param name="version">The PS1 file version.</param>
    /// <param name="mesh">The face's mesh, whose normals the engine lights.</param>
    /// <param name="face">The lit face.</param>
    /// <param name="palette">The file's RGBs palette, read by Gouraud faces.</param>
    /// <param name="light">The rig the item is drawn with.</param>
    /// <param name="itemTransform">
    ///     The item's placement in glTF space. The light is fixed in the world, so the model's normals are turned
    ///     by the item's rotation before they are lit; the translation is ignored.
    /// </param>
    /// <returns>The lit colour of each corner, in the face's own domain (128 neutral when textured, 255 otherwise).</returns>
    internal static (Vector4 C0, Vector4 C1, Vector4 C2, Vector4 C3) LightFace(
        ushort version,
        PsxMesh mesh,
        PsxFace face,
        Vector4[]? palette,
        PsxEngineLight light,
        Matrix4x4 itemTransform)
    {
        var authored = PsxGeometryHelpers.ComputePsxFaceColors(version, face, palette);
        var c0 = LightCorner(face, authored.C0, CornerNormal(mesh, face, 0), light, itemTransform);
        var c1 = LightCorner(face, authored.C1, CornerNormal(mesh, face, 1), light, itemTransform);
        var c2 = LightCorner(face, authored.C2, CornerNormal(mesh, face, 2), light, itemTransform);
        var c3 = face.IsQuad
            ? LightCorner(face, authored.C3, CornerNormal(mesh, face, 3), light, itemTransform)
            : c0;
        return (c0, c1, c2, c3);
    }

    /// <summary>
    ///     The light the engine stores for one corner of a lit face of a static item, which multiplies whatever the
    ///     corner's colour-table entry holds when the face is drawn.
    /// </summary>
    /// <param name="mesh">The face's mesh.</param>
    /// <param name="face">The lit face.</param>
    /// <param name="slot">The corner, 0 to 3.</param>
    /// <param name="light">The rig the item is drawn with.</param>
    /// <param name="itemTransform">The item's placement in glTF space; only its rotation is used.</param>
    /// <returns>The stored light, or null for a malformed face whose normal is missing, which keeps its authored colour.</returns>
    internal static (int R, int G, int B)? StoredCornerLight(
        PsxMesh mesh,
        PsxFace face,
        int slot,
        PsxEngineLight light,
        Matrix4x4 itemTransform)
    {
        return CornerNormal(mesh, face, slot) is { } normal ? light.StoredLight(ToWorld(normal, itemTransform)) : null;
    }

    /// <summary>
    ///     Lights one corner of a lit face of a SKINNED character. A corner that uses its own normal takes the
    ///     attachment-resolved normal — the same normal the skinned writer exports — so a stitched corner's colour
    ///     agrees with its shipped NORMAL.
    /// </summary>
    /// <param name="psxFile">The character file, for its palette and stitched attachments.</param>
    /// <param name="meshIndex">The face's mesh index.</param>
    /// <param name="mesh">The face's mesh.</param>
    /// <param name="face">The lit face.</param>
    /// <param name="slot">The corner, 0 to 3.</param>
    /// <param name="light">The rig the caller named.</param>
    /// <returns>The lit colour of the corner, in the face's own domain.</returns>
    internal static Vector4 LightCorner(
        PsxMeshFile psxFile,
        int meshIndex,
        PsxMesh mesh,
        PsxFace face,
        int slot,
        PsxEngineLight light)
    {
        var authored = PsxGeometryHelpers.ComputePsxFaceColors(psxFile.Version, face, psxFile.GouraudPalette);
        var colour = slot switch
        {
            0 => authored.C0,
            1 => authored.C1,
            2 => authored.C2,
            3 => authored.C3,
            _ => throw new ArgumentOutOfRangeException(nameof(slot))
        };
        var normal = UsesCornerNormals(face)
            ? AttachedCornerNormal(psxFile, meshIndex, mesh, face, slot)
            : FaceNormal(mesh, face);
        return LightCorner(face, colour, normal, light, Matrix4x4.Identity);
    }

    private static Vector4 LightCorner(
        PsxFace face,
        Vector4 authored,
        PsxNormal? normal,
        PsxEngineLight light,
        Matrix4x4 itemTransform)
    {
        // The reader refuses a face whose normal index is past the mesh's normals, so a missing normal only
        // happens on a malformed fixture; it keeps the authored colour.
        if (normal is null)
        {
            return authored;
        }

        var scale = face.IsTextured ? TexturedNeutral : UntexturedFull;
        var stored = light.StoredLight(ToWorld(normal, itemTransform));
        var (r, g, b) = PsxEngineLight.Shade(
            ToByte(authored.X * scale),
            ToByte(authored.Y * scale),
            ToByte(authored.Z * scale),
            stored);
        return new Vector4(r / scale, g / scale, b / scale, authored.W);
    }

    private static PsxNormal? CornerNormal(PsxMesh mesh, PsxFace face, int slot)
    {
        if (UsesCornerNormals(face))
        {
            var vertexIndex = PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot);
            if (vertexIndex < mesh.Normals.Count)
            {
                return mesh.Normals[(int)vertexIndex];
            }
        }

        return FaceNormal(mesh, face);
    }

    private static PsxNormal? AttachedCornerNormal(
        PsxMeshFile psxFile,
        int meshIndex,
        PsxMesh mesh,
        PsxFace face,
        int slot)
    {
        var vertexIndex = PsxGeometryHelpers.GetPsxFaceVertexIndex(face, slot);
        if (vertexIndex < mesh.Vertices.Count)
        {
            var resolved = PsxCharacterMeshResolver.ResolveVertex(psxFile, meshIndex, vertexIndex);
            if (resolved is
                {
                    UsedAttachment: true, AttachmentResolved: true, SourceMeshIndex: >= 0, SourceVertexIndex: >= 0
                }
                && resolved.SourceMeshIndex < psxFile.Meshes.Count)
            {
                var source = psxFile.Meshes[resolved.SourceMeshIndex];
                if (source.HasPerVertexNormals
                    && resolved.SourceVertexIndex < source.VertexCount
                    && resolved.SourceVertexIndex < source.Normals.Count)
                {
                    return source.Normals[resolved.SourceVertexIndex];
                }
            }
        }

        return CornerNormal(mesh, face, slot);
    }

    private static PsxNormal? FaceNormal(PsxMesh mesh, PsxFace face)
    {
        return face.NormalIndex < mesh.Normals.Count ? mesh.Normals[(int)face.NormalIndex] : null;
    }

    /// <summary>
    ///     Turns a model-space PS1 normal into the world. glTF space is PS1 space with Y and Z negated, and the
    ///     placement is a glTF transform, so the normal goes to glTF space, through the rotation and back. An
    ///     unrotated item keeps its normal exactly.
    /// </summary>
    private static Vector3 ToWorld(PsxNormal normal, Matrix4x4 itemTransform)
    {
        var world = Vector3.TransformNormal(new Vector3(normal.X, -normal.Y, -normal.Z), itemTransform);
        return new Vector3(world.X, -world.Y, -world.Z);
    }

    private static byte ToByte(float value)
    {
        return (byte)Math.Clamp((int)MathF.Round(value), 0, 255);
    }
}
