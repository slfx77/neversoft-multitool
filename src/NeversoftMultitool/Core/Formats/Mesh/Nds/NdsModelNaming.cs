using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     Names a DS model the way the studio did — <c>skate_s</c>, <c>videotape</c>,
///     <c>Level_Alcatraz_Visual__Box03</c> — instead of the two hex ids the loader
///     composes its filename from.
///     Both halves need the CART, not just the container: the set names come from
///     re-hashing strings in ARM9 and the overlays (<see cref="NdsSetNames" />) and
///     the per-piece names from the manifest tables there
///     (<see cref="NdsModelSetManifest" />). A bare extracted <c>.gob</c> carries no
///     code, so every name is optional and the caller keeps the filename.
///     Reading those tables costs a pass over a couple of megabytes of code, and a
///     scanner asks for one name per row across thousands of rows, so the result is
///     cached per container. The cache holds names, never archive handles, so it
///     cannot keep a file open.
/// </summary>
public static class NdsModelNaming
{
    private static readonly ConditionalWeakTable<IArchiveFileSystem, Lazy<NdsModelNames>> Cache = new();

    /// <summary>
    ///     The names for this open container, harvested once even when several model rows are scanned in parallel.
    ///     Returns an empty map — not null — for a container with no cart behind it.
    /// </summary>
    public static NdsModelNames For(IArchiveFileSystem container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return Cache.GetValue(container, static source => new Lazy<NdsModelNames>(() => Build(source))).Value;
    }

    private static NdsModelNames Build(IArchiveFileSystem container)
    {
        var cart = container.Parent;
        if (cart == null)
        {
            return NdsModelNames.Empty;
        }

        try
        {
            var sets = NdsCartManifests.ReadSetNames(cart, container);
            var manifests = NdsCartManifests.Read(cart, container);
            var pieces = new Dictionary<(uint, uint), string>();
            foreach (var (idA, manifest) in manifests)
            {
                foreach (var piece in manifest.Pieces)
                {
                    if (piece.Name != null)
                    {
                        pieces[(idA, piece.IdB)] = piece.Name;
                    }
                }
            }

            // The clip binding is read from the code directly rather than from the
            // manifests, because a manifest is only accepted for a set with several
            // geometry files — and most animated models are one-piece sets, so the
            // manifest route reached barely a seventh of them.
            return new NdsModelNames(
                sets, pieces, NdsCartManifests.ReadAnimationBindings(cart, container));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException
                                       or EndOfStreamException or NotSupportedException)
        {
            return NdsModelNames.Empty;
        }
    }
}
