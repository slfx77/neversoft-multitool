// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Decides whether the native packet route may expand the sprite corners of one PS1 v3 or v4 mesh.</summary>
/// <remarks>
///     <para>
///         The game expands sprite corners in one place, the block path of its item renderer, which it takes only
///         for an item whose three angles are zero and whose flag 0x200 is clear (Spider-Man final
///         0x80076DCC-0x80076DE4, THPS1 final 0x8008430C-0x80084338, Apocalypse 0x8007F0A4-0x8007F0D0). Its other
///         path transforms every vertex as a position and has no sprite branch, so what a rotated sprite item looks
///         like is not established. A mesh is therefore admitted only when its corners are in the one arrangement
///         <see cref="PsxSpriteCornerLayout" /> reads, the build's executable gave the expansion constants, and every
///         object placing the mesh is such an unrotated item.
///     </para>
///     <para>
///         A mesh that no object places is reached only as another mesh's next level of detail. The writer does
///         not emit it, so it needs no object.
///     </para>
///     <para>
///         <see cref="SourceReason" /> checks a mesh of the file native admission reads. <see cref="ItemReason" />
///         checks one item as the writer emits it, so that a sprite mesh of any other file in the same document
///         carries the same verdict on its primitives.
///     </para>
/// </remarks>
internal static class PsxSpriteCornerAdmission
{
    /// <summary>Why a build whose executable did not give the expansion constants keeps its sprite meshes refused.</summary>
    internal const string MissingExpansionReason =
        "Sprite corners need the sprite expansion constants of the game's executable (the BlockVertices sprite " +
        "handler, and either one SetResolution whose non-interlaced callers all pass the same immediate mode with " +
        "PixelAspectX 4096 together with the camera view build, or one view build that stretches row 0 by 8/5); " +
        "this build's executable does not establish them.";

    /// <summary>The item flag that sends an item down the path without a sprite branch, whatever its angles.</summary>
    private const uint RotatedPathFlag = 0x200;

    /// <summary>Checks one v3 or v4 mesh that holds sprite vertices, with every object of its file that places it.</summary>
    /// <param name="file">The source file.</param>
    /// <param name="mesh">One of the file's meshes, with at least one vertex whose type has bit 0x10.</param>
    /// <param name="expansion">The build's expansion constants, or null when its executable did not give them.</param>
    /// <returns>A capability reason naming the mesh and what refuses it, or null when its corners can be expanded.</returns>
    internal static string? SourceReason(PsxMeshFile file, PsxMesh mesh, PsxSpriteExpansion? expansion)
    {
        var meshIndex = file.Meshes.IndexOf(mesh);
        if (LayoutReason(mesh, meshIndex) is { } layoutReason)
        {
            return layoutReason;
        }

        if (expansion is null)
        {
            return MissingExpansionReason;
        }

        for (var objectIndex = 0; objectIndex < file.Objects.Count; objectIndex++)
        {
            var item = file.Objects[objectIndex];
            if (item.MeshIndex == meshIndex && PlacementReason(item, objectIndex) is { } placementReason)
            {
                return placementReason;
            }
        }

        return null;
    }

    /// <summary>Checks the item that draws one emitted sprite mesh: its mesh's corners and its own placement.</summary>
    /// <param name="file">The file the item belongs to.</param>
    /// <param name="objectIndex">The item's object record; its mesh holds sprite vertices.</param>
    /// <returns>A capability reason naming the mesh or the object, or null when the game expands the item's corners.</returns>
    /// <remarks>The build's expansion constants are a fact of the document, not of the item, and are checked there.</remarks>
    internal static string? ItemReason(PsxMeshFile file, int objectIndex)
    {
        var item = file.Objects[objectIndex];
        return LayoutReason(file.Meshes[item.MeshIndex], item.MeshIndex) ?? PlacementReason(item, objectIndex);
    }

    private static string? LayoutReason(PsxMesh mesh, int meshIndex)
    {
        return PsxSpriteCornerLayout.TryRead(mesh, out _, out var reason)
            ? null
            : $"Mesh {meshIndex} holds sprite vertices outside the one arrangement whose expansion is " +
              $"established. {reason}";
    }

    private static string? PlacementReason(PsxMeshObject item, int objectIndex)
    {
        if (!item.Angles.IsZero)
        {
            return $"Object {objectIndex} places sprite mesh {item.MeshIndex} as a rotated sprite item (angles " +
                   $"{item.Angles.X}, {item.Angles.Y}, {item.Angles.Z}); the game expands sprite corners only " +
                   "for an item whose angles are all zero.";
        }

        if ((item.Flags & RotatedPathFlag) != 0)
        {
            return $"Object {objectIndex} places sprite mesh {item.MeshIndex} with item flag 0x200, which sends the " +
                   "item down the game's rotated path; that path does not expand sprite corners.";
        }

        return null;
    }
}
