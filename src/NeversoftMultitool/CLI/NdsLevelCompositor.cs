using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Composites multi-piece model sets into levels.
///     A DS level IS a model set: its overlay's manifest lists one idA with a run
///     of geometry idBs (Sk8land's downtown set carries 135 pieces), and the
///     pieces are authored in WORLD space — their header bounding boxes tile the
///     level's whole footprint rather than centring on the origin (measured:
///     2 of 135 pieces near origin, combined extent ~1,140x1,136 units). So a
///     level assembles by simply merging every geometry file that shares an idA,
///     the same way THAW worldzone sectors do; the pieces even share the set's
///     one texture bank by construction.
/// </summary>
internal static class NdsLevelCompositor
{
    /// <summary>Groups the container's named geometry entries by model-set idA.</summary>
    public static Dictionary<uint, List<(uint IdB, ArchiveEntry Entry)>> GroupSets(
        IArchiveFileSystem container)
    {
        var sets = new Dictionary<uint, List<(uint, ArchiveEntry)>>();
        foreach (var entry in container.Entries)
        {
            if (!NdsModelSet.TryParseGeometryName(
                    GobNames.TryResolve(entry.Crc), out var idA, out var idB))
            {
                continue;
            }

            if (!sets.TryGetValue(idA, out var list))
            {
                sets[idA] = list = [];
            }

            list.Add((idB, entry));
        }

        return sets;
    }
}
