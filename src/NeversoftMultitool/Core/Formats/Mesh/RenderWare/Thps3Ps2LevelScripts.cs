// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     The global scripts of a THPS3 PS2 install, which a level's start script calls, read from where its level list is: the
///     script files beside it, or else the scripts folder of qb.pre.
/// </summary>
internal static class Thps3Ps2LevelScripts
{
    private const string Extension = ".qb";
    private const string PackageFolder = "scripts/";

    /// <summary>Reads the script files in the level list's own folder.</summary>
    /// <param name="list">The level list.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The scripts, or none when the folder cannot be read.</returns>
    internal static IReadOnlyList<QbFile> ReadBeside(AssetSource list, CancellationToken token)
    {
        if (list is ArchiveAssetSource archived)
        {
            var folder = Folder(archived.Entry.FullName);
            return Parse(archived.Backend.Entries.Where(entry => Same(Folder(entry.FullName), folder) && IsScript(entry.FullName))
                .Select(entry => (AssetSource)new ArchiveAssetSource(archived.Backend, entry)), token);
        }

        if (list.FileSystemPath is not { } path || Path.GetDirectoryName(path) is not { } directory)
        {
            return [];
        }

        return Parse(new DirectoryInfo(directory).EnumerateFiles("*" + Extension)
            .Where(static file => (file.Attributes & FileAttributes.ReparsePoint) == 0)
            .OrderBy(static file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static file => (AssetSource)new FileSystemAssetSource(file.FullName)), token);
    }

    /// <summary>Reads the scripts folder of qb.pre, and closes the package.</summary>
    /// <param name="package">The opened qb.pre.</param>
    /// <param name="token">Cancels the reading.</param>
    internal static IReadOnlyList<QbFile> ReadPackage(ArchiveAssetBackend? package, CancellationToken token) =>
        Thps3Ps2ParkCatalog.ReadOwned(package, archive => Parse(archive.Entries
            .Where(entry => Same(Folder(entry.FullName), PackageFolder) && IsScript(entry.FullName))
            .Select(entry => (AssetSource)new ArchiveAssetSource(archive, entry)), token), token) ?? [];

    private static QbFile[] Parse(IEnumerable<AssetSource> files, CancellationToken token) =>
        [.. files.Select(file => ScriptAssetParser.ParseQb(file, token))];

    private static string Folder(string path)
    {
        var normalized = path.Replace('\\', '/').TrimStart('/');
        return normalized[..(normalized.LastIndexOf('/') + 1)];
    }

    private static bool IsScript(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
    private static bool Same(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
}
