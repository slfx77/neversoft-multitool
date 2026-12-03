// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Discovers the two original THPS4 handset scenes and their rider compositions.</summary>
internal static class Thps4J2MeLevel2DSource
{
    internal const string EntryPoint = "THPS4.class";

    internal static IReadOnlyList<HandsetLevel2DSource> ReadFolder(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = File.Exists(Path.Combine(path, EntryPoint)) ? path : Path.Combine(path, "Contents");
        if (!File.Exists(Path.Combine(directory, EntryPoint)))
        {
            return [];
        }
        var paths = Directory.GetFiles(directory);
        return Read(paths.Select(file => new FileSystemAssetSource(file)), paths, token);
    }

    internal static IReadOnlyList<HandsetLevel2DSource> ReadArchive(ArchiveAssetBackend archive,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (archive.Type != ArchiveAssetType.Jar || archive.FindByPath(EntryPoint) is null)
        {
            return [];
        }
        return Read(archive.Entries.Where(entry => entry.FullName == entry.Name)
            .Select(entry => new ArchiveAssetSource(archive, entry)), [archive.ArchivePath], token);
    }

    private static HandsetLevel2DSource[] Read(IEnumerable<AssetSource> members,
        IReadOnlyList<string> protectedPaths, CancellationToken token)
    {
        var resources = new Dictionary<string, AssetSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in members)
        {
            token.ThrowIfCancellationRequested();
            if (!resources.TryAdd(member.EntryName, member))
            {
                return [];
            }
        }
        try
        {
            var scene = Thps4J2MeSceneFile.Read(resources, token);
            return Thps4J2MeSceneFile.BackgroundNames.Select((name, index) =>
                new HandsetLevel2DSource("THPS4 J2ME Level", name, resources[name + ".png"], protectedPaths,
                    cancellation => new Level2DRender(Thps4J2MeSceneFile.Width, Thps4J2MeSceneFile.Height,
                        scene.Render(index, token: cancellation).Composite))).ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            // Incomplete extractions and other handset revisions do not own these scene definitions.
            return [];
        }
    }
}
