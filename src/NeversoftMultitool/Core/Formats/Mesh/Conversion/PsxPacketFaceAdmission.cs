// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The source checks of the static PS1 profiles for a set of meshes of one file: light rigs, sprites, stitched
///     references, packet commands, semi-transparency, wibbles and texture identities, in that order.
/// </summary>
/// <remarks>
///     The whole-file adapter asks it for every mesh of the selected file. A level's subset asks it per object, for
///     the mesh a node range was written from, with the caller's own still-picture state.
/// </remarks>
internal static class PsxPacketFaceAdmission
{
    /// <summary>Finds the first reason the static profile cannot draw the given meshes as the game does.</summary>
    /// <param name="file">The PS1 file the meshes belong to.</param>
    /// <param name="meshIndices">The meshes to check, in the order to check them.</param>
    /// <param name="revision">The profile revision: 3 or 4 for packet scenes, 6 for the v6 native profile.</param>
    /// <param name="stillFrame">Whether pulses and wibbles are kept (stored for a picture, or run by the build).</param>
    /// <param name="unlit">Whether the game's executable gives no light rig for this file's lit faces.</param>
    /// <param name="resolvedHashes">Texture checksums that some emitted primitive binds to a prepared image.</param>
    /// <param name="spriteExpansion">The build's sprite-corner constants, or null when the executable gave none.</param>
    /// <param name="token">Cancels between meshes, vertices and faces.</param>
    /// <returns>The first capability reason, or null when every face of the meshes passes.</returns>
    internal static string? FirstReason(PsxMeshFile file, IEnumerable<int> meshIndices, ushort revision,
        bool stillFrame, bool unlit, IReadOnlySet<uint> resolvedHashes, PsxSpriteExpansion? spriteExpansion,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(meshIndices);
        ArgumentNullException.ThrowIfNull(resolvedHashes);
        var packetProfile = revision != 6;
        foreach (var meshIndex in meshIndices)
        {
            token.ThrowIfCancellationRequested();
            var mesh = file.Meshes[meshIndex];
            if (unlit && (mesh.UsesDynamicLighting || (mesh.Flags & 4) != 0))
            {
                return "Native PS1 packet preview has no engine light rig for this game's source dynamic lighting.";
            }
            if (mesh.StitchFailureCount != 0)
            {
                return "Source sprites and stitched references require their existing PSX presentation.";
            }
            // A v3 or v4 mesh with sprite vertices is admitted whole or refused for its own reason: its corners must be
            // in the one established arrangement, which holds no other vertex type, on items the game draws unrotated,
            // in a build whose executable gave the expansion constants.
            var spriteMesh = PsxSpriteCornerStreams.IsEstablishedRevision(revision) && mesh.HasSpriteVertices;
            if (spriteMesh && PsxSpriteCornerAdmission.SourceReason(file, mesh, spriteExpansion) is { } spriteReason)
            {
                return spriteReason;
            }
            foreach (var vertex in spriteMesh ? [] : mesh.Vertices)
            {
                token.ThrowIfCancellationRequested();
                if ((revision == 4 && vertex.Type != 0) || vertex.IsSpriteVertex || PsxMeshSemantics.IsExactStitchedReference(vertex.Type))
                {
                    return "Source sprites and stitched references require their existing PSX presentation.";
                }
            }
            // A PS1 file also holds faces this document does not draw: invisible faces, other levels of detail
            // and hidden objects, whose textures no primitive binds. An emitted textured corner without its
            // image fails the packet corner check of the adapter; the v6 profile keeps requiring every face's texture.
            foreach (var face in mesh.Faces.Concat(mesh.InvisibleFaces))
            {
                token.ThrowIfCancellationRequested();
                if (unlit && PsxEngineLightBake.IsLit(face))
                {
                    return "Native PS1 packet preview has no engine light rig for this game's source face lighting.";
                }
                if (packetProfile && !PsxV3PacketAttributes.HasSupportedSourcePacket(face, file.GouraudPalette))
                {
                    return "PS1 packet preview requires modulated polygons with complete Gouraud palettes and supported GPU commands.";
                }
                var semiTransparentFlag = (face.Flags & PsxFaceFlags.SemiTransparent) != 0;
                // The packet route draws the four PS1 blend equations; the v6 profile has no source blend state.
                if ((packetProfile ? face.IsSemiTransparent != semiTransparentFlag : face.IsSemiTransparent || semiTransparentFlag) ||
                    (face.TextureWibble is not null && !stillFrame))
                {
                    return "Source face semi-transparency and surface wibbles require their existing PSX presentation.";
                }
                // The face flag says whether the face is textured; its identifier says which texture. An index
                // past the checksum table names none, while checksum 0 is checked like any other.
                var hasTexturePayload = (face.Flags & PsxFaceFlags.TexturePayload) != 0;
                if (face.IsTextured != hasTexturePayload ||
                    (!packetProfile && (face.IsTextured || hasTexturePayload) &&
                     (face.TextureId is not { } textureId || !resolvedHashes.Contains(textureId))))
                {
                    return "A source textured face must retain its resolved material-bound image; untextured fallbacks are not native substitutes.";
                }
            }
        }
        return null;
    }
}
