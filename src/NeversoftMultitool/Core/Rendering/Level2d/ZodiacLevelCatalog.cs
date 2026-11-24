using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Identifies the eight THSL scene members that the original game registers as park surfaces.</summary>
internal static class ZodiacLevelCatalog
{
    internal const int MaxMemberBytes = 4 * 1024 * 1024;
    private static readonly Dictionary<string, string> Parks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cal_coll.lvc"] = "College", ["alcatraz.lvc"] = "Alcatraz", ["kona.lvc"] = "Kona",
        ["shipyard.lvc"] = "Shipyard", ["zoo.lvc"] = "Zoo", ["london.lvc"] = "London",
        ["zone.lvc"] = "Zone", ["cellblock.lvc"] = "Cellblock"
    };

    internal static bool IsLevelArchiveName(string path) =>
        string.Equals(Path.GetFileName(path), "THSL.dat", StringComparison.OrdinalIgnoreCase);

    internal static bool IsLevelMember(string name) => Parks.ContainsKey(name);

    internal static string GetDisplayName(string name) => Parks[name];

    internal static IEnumerable<ArchiveAssetSource> ReadFolderArchive(string datPath, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return IsLevelArchiveName(datPath) &&
               owner.OpenFolderArchive(datPath, token, ".dat", ArchiveAssetType.Zodiac) is { } archive
            ? ReadArchive(archive, token) : [];
    }

    internal static IEnumerable<ArchiveAssetSource> ReadArchive(ArchiveAssetBackend archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (archive.Type != ArchiveAssetType.Zodiac) yield break;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (IsLevelMember(entry.FullName) && entry.Size is > 0 and <= MaxMemberBytes)
                yield return new ArchiveAssetSource(archive, entry);
        }
    }
}
