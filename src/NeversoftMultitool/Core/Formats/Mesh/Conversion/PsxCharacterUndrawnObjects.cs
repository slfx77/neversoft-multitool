// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The parts of a PlayStation character that one import does not draw, named in one place so the writer that
///     emits the geometry and the adapter that checks what a picture needs cannot disagree.
/// </summary>
/// <remarks>
///     Three sources make up the set: the alternate parts that were not chosen and the parts a game mask hides
///     (<see cref="PsxVisibilityResolver" />), the boxes that only steer a spline appendage, which the game's own
///     masks hide (Scorpion's tail parts 17 to 23, Doctor Octopus's tentacle parts), and, when no clip places it, the
///     tip that sits on the end of such an appendage (Scorpion's Hook01, stored far below the feet and moved onto the
///     tail by every clip). The tail and tentacles themselves are built at run time and are not in the file.
/// </remarks>
internal static class PsxCharacterUndrawnObjects
{
    /// <summary>Finds the objects this import leaves out.</summary>
    /// <param name="file">The parsed character file.</param>
    /// <param name="chains">The spline controller chains discovered for the file.</param>
    /// <param name="hidden">The objects the visibility choices hide, or null for none.</param>
    /// <param name="reconstruct">Whether the import rebuilds the spline appendages from a clip, which places the tip.</param>
    /// <returns>The object indices that are not drawn.</returns>
    internal static IReadOnlySet<int> Find(PsxMeshFile file, IReadOnlyList<PsxSplineControllerChain> chains,
        IReadOnlySet<int>? hidden, bool reconstruct)
    {
        var undrawn = PsxSplineAppendageGeometry.BuildControllerObjectSet(chains);
        if (hidden is not null)
        {
            undrawn.UnionWith(hidden);
        }

        if (!reconstruct)
        {
            undrawn.UnionWith(PsxSplineAppendageGeometry.FindEmbeddedTipPlacements(file, chains).Keys);
        }

        return undrawn;
    }

    /// <summary>Finds the meshes no drawn object reaches, together with the lower levels of detail.</summary>
    /// <param name="file">The parsed character file.</param>
    /// <param name="undrawnObjects">The objects <see cref="Find" /> gave for the import.</param>
    /// <returns>The mesh indices whose textures, stitches and effects a picture does not need.</returns>
    internal static HashSet<int> MeshesNotDrawn(PsxMeshFile file, IReadOnlySet<int> undrawnObjects)
    {
        var notDrawn = PsxGeometryHelpers.BuildPsxLodVariantSet(file);
        if (undrawnObjects.Count == 0)
        {
            return notDrawn;
        }

        var drawn = new HashSet<int>();
        for (var objectIndex = 0; objectIndex < file.Objects.Count; objectIndex++)
        {
            if (!undrawnObjects.Contains(objectIndex))
            {
                drawn.Add(PsxMeshSemantics.GetCharacterMeshIndex(file, objectIndex));
            }
        }

        for (var meshIndex = 0; meshIndex < file.Meshes.Count; meshIndex++)
        {
            if (!drawn.Contains(meshIndex))
            {
                notDrawn.Add(meshIndex);
            }
        }

        return notDrawn;
    }
}
