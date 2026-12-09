// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The parts of a PlayStation character that one import does not draw, named in one place so the writer that
///     emits the geometry and the adapter that checks what a picture needs cannot disagree.
/// </summary>
/// <remarks>
///     Two sources make up the set: the alternate parts that were not chosen and the parts a game mask hides
///     (<see cref="PsxVisibilityResolver" />), and the boxes that only steer a spline appendage, which the game's own
///     masks hide (Scorpion's tail parts 17 to 23, Doctor Octopus's tentacle parts). The tail and the tentacles
///     themselves are built every frame from those boxes (<see cref="PsxSplineAppendageWriter" />); Scorpion's hook,
///     Hook01, is an ordinary animated part the tail's code only reads, and is drawn like the others.
/// </remarks>
internal static class PsxCharacterUndrawnObjects
{
    /// <summary>Finds the objects this import leaves out.</summary>
    /// <param name="file">The parsed character file.</param>
    /// <param name="chains">The spline controller chains discovered for the file.</param>
    /// <param name="hidden">The objects the visibility choices hide, or null for none.</param>
    /// <returns>The object indices that are not drawn.</returns>
    internal static IReadOnlySet<int> Find(PsxMeshFile file, IReadOnlyList<PsxSplineControllerChain> chains,
        IReadOnlySet<int>? hidden)
    {
        ArgumentNullException.ThrowIfNull(file);
        var undrawn = PsxSplineAppendageGeometry.BuildControllerObjectSet(chains);
        if (hidden is not null)
        {
            undrawn.UnionWith(hidden);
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
