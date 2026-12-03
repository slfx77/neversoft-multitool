using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.Mesh.Nds;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Finds a model's animation clips by the loader's own naming: model
///     <c>.\&lt;idA&gt;.&lt;idB&gt;.geometry.bin</c> owns clips
///     <c>.\&lt;idA&gt;.&lt;idB&gt;.&lt;n&gt;.animation.bin</c>, with original index gaps retained.
///     Only models whose name was recovered can reach their clips — the ids are
///     unrecoverable from content alone.
/// </summary>
internal sealed class NdsClipSource
{
    private readonly Dictionary<uint, ArchiveEntry?> _byKey;
    private readonly IArchiveFileSystem _container;

    private NdsClipSource(IArchiveFileSystem container, Dictionary<uint, ArchiveEntry?> byKey)
    {
        _container = container;
        _byKey = byKey;
    }

    public static NdsClipSource Build(IArchiveFileSystem container)
    {
        var byKey = new Dictionary<uint, ArchiveEntry?>(container.Entries.Count);
        foreach (var entry in container.Entries)
        {
            if (!byKey.TryAdd(entry.Crc, entry))
            {
                byKey[entry.Crc] = null;
            }
        }

        return new NdsClipSource(container, byKey);
    }

    public List<(string Name, NdsAnimationFile Clip)> ClipsFor(ArchiveEntry geometryEntry)
    {
        var clips = new List<(string, NdsAnimationFile)>();
        if (!NdsModelSet.TryParseGeometryName(
                GobNames.TryResolve(geometryEntry.Crc), out var idA, out var idB))
        {
            return clips;
        }

        for (var n = 0; n < NdsModelCompanions.IndexedClipLimit; n++)
        {
            var name = NdsModelSet.ClipName(idA, idB, n);
            if (!_byKey.TryGetValue(GobNames.Hash(name), out var entry) ||
                entry is null || !entry.Name.Equals(name[2..], StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            byte[] data;
            try
            {
                data = _container.ReadEntry(entry);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                continue;
            }

            if (NdsAnimationFile.TryParse(data, out var clip))
            {
                clips.Add(($"anim_{n}", clip));
            }
        }

        if (clips.Count > 0)
        {
            return clips;
        }

        // Downhill Jam and Proving Ground give a model ONE clip under a single
        // opaque id that nothing in the model itself carries — those ids hash onto
        // no authored name and coincide with no geometry id. The cart's manifest
        // record states the link beside the geometry pair.
        var animationId = NdsModelNaming.For(_container).AnimationIdFor(idA, idB);
        if (animationId == 0)
        {
            return clips;
        }

        var stated = _container.FindByPath($"{animationId:x8}.animation.bin");
        if (stated == null)
        {
            return clips;
        }

        try
        {
            if (NdsAnimationFile.TryParse(_container.ReadEntry(stated), out var single))
            {
                clips.Add(("anim_0", single));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            // A clip that will not read leaves the model static.
        }

        return clips;
    }
}
