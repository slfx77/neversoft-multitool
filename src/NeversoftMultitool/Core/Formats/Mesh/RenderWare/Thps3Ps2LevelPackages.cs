using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Locates the manifest's exact level and sky paths across the runtime PREs of one THPS3 PS2 disc.</summary>
internal static class Thps3Ps2LevelPackages
{
    private const string ManifestPath = "Scripts/levels.qb";

    /// <summary>
    ///     Borrows the selected package and reads optional nodes once for both callbacks.
    ///     Parsed nodes are detached; sky sources are borrowed only during their callback.
    /// </summary>
    internal static Thps3Ps2LevelManifest.Entry? Read(ArchiveAssetSource source, Action<ArchiveAssetSource> readSky,
        CancellationToken token, Action<Thps3Ps2ParkRestart>? readRestart = null, Action<QbFile>? readNodes = null)
    {
        token.ThrowIfCancellationRequested();
        var memberPath = Normalize(source.Entry.FullName);
        if (source.Backend.Type is not (ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre) ||
            !memberPath.StartsWith("Levels/", StringComparison.OrdinalIgnoreCase) ||
            !memberPath.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase) ||
            FindUnique(source.Backend.Entries, memberPath) != source.Entry)
            return null;

        if (FindInstall(source.Backend, token) is not { } install) return null;
        var mainPackage = install.Packages.Where(p => Same(p.Name, install.SelectedName)).Take(2).ToArray();
        if (mainPackage.Length != 1) return null;
        var qb = ReadManifest(install, token);
        if (qb is null || !Thps3Ps2LevelManifest.TryParse(qb, out var levels)) return null;
        var level = levels.FirstOrDefault(entry => Same(entry.LevelAssetPath, memberPath));
        if (level is null) return null; // Includes a sky selected directly and editor-only levels.

        // The Tutorials sky is in Sk3Ed_Bch.pre. Search the stored member paths, independent of package stems.
        // Only the table is read here: the PRE reader seeks past all texture, model and animation payloads.
        Package? skyPackage = null;
        Package? nodePackage = null;
        var nodeCopies = 0;
        foreach (var package in install.Packages)
        {
            token.ThrowIfCancellationRequested();
            var selected = package == mainPackage[0];
            var table = selected ? source.Backend.Entries : ReadTable(package);
            if (!selected && FindUnique(table, memberPath) is not null) return null;
            if (level.SkyAssetPath is { } skyPath && FindUnique(table, skyPath) is not null)
            {
                if (skyPackage is not null) return null;
                skyPackage = package;
            }
            if ((readRestart is not null || readNodes is not null) &&
                level.NodeArrayAssetPath is { } nodePath && nodeCopies < 2)
            {
                foreach (var entry in table)
                {
                    if (Same(Normalize(entry.FullName), nodePath))
                    {
                        nodePackage = package;
                        if (++nodeCopies == 2)
                        {
                            break;
                        }
                    }
                }
            }
        }
        if (level.SkyAssetPath is { } skyMember)
        {
            if (skyPackage is null)
            {
                return null;
            }
            if (skyPackage == mainPackage[0])
            {
                readSky(new ArchiveAssetSource(source.Backend, FindUnique(source.Backend.Entries, skyMember)!));
            }
            else
            {
                var archive = skyPackage.OpenArchive();
                using var owner = archive?.FileSystem;
                if (archive is null || FindUnique(archive.Entries, skyMember) is not { } sky)
                {
                    return null;
                }
                readSky(new ArchiveAssetSource(archive, sky));
            }
        }
        if (nodeCopies == 1 && nodePackage is not null && level.NodeArrayAssetPath is { } path &&
            install.Packages.Count(package => Same(package.Name, nodePackage.Name)) == 1 &&
            ReadNodes(nodePackage, mainPackage[0], source.Backend, path, token) is { } nodes)
        {
            if (readRestart is not null && Thps3Ps2ParkRestart.Read(nodes, token) is { } restart)
            {
                readRestart(restart);
            }
            token.ThrowIfCancellationRequested();
            readNodes?.Invoke(nodes);
        }
        token.ThrowIfCancellationRequested();
        return level;
    }

    /// <summary>Parses the optional owned node script once; callbacks receive detached parsed data.</summary>
    private static QbFile? ReadNodes(Package package, Package selected, ArchiveAssetBackend borrowed,
        string member, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var script = package == selected
                ? Thps3Ps2ParkRestart.ParseScript(new ArchiveAssetSource(borrowed, FindUnique(borrowed.Entries, member)!), token)
                : Thps3Ps2ParkCatalog.ReadOwnedScript(package.OpenArchive(), member, Thps3Ps2ParkRestart.ParseScript, token);
            return script is { Tokens.Count: > 0 } && script.Tokens[^1].Type == QbTokenType.EndOfFile ? script : null;
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return null;
        }
    }

    private static Install? FindInstall(ArchiveAssetBackend selected, CancellationToken token)
    {
        if (selected.FileSystem.Parent is { Parent: null, Type: ArchiveAssetType.Wad } parent &&
            Same(Path.GetFileName(parent.ContainerPath), "SKATE3.WAD") &&
            selected.DisplayPath.StartsWith(parent.DisplayPath + "::", StringComparison.Ordinal) &&
            ArchiveAssetBackend.TryBorrowLegacy(parent) is { } wad)
        {
            var selectedPath = Normalize(selected.DisplayPath[(parent.DisplayPath.Length + 2)..]);
            if (!IsPackagedPre(selectedPath)) return null;
            var packages = wad.Entries.Where(entry => IsPackagedPre(Normalize(entry.FullName)))
                .Select(entry => new Package(Normalize(entry.FullName)[4..], () => parent.OpenRead(entry, token),
                    () => wad.TryOpenNested(entry, token))).ToArray();
            var manifest = FindUnique(wad.Entries, ManifestPath);
            return new Install(selectedPath[4..], packages, manifest is null ? null : new ArchiveAssetSource(wad, manifest));
        }
        var pre = new FileInfo(selected.ArchivePath).Directory;
        if (selected.FileSystem.Parent is not null || pre?.Parent is not { } data ||
            !Same(pre.Name, "pre") || !Same(data.Name, "SKATE3")) return null;
        var files = pre.EnumerateFiles().Where(file => Same(file.Extension, ".pre") &&
                                                        (file.Attributes & FileAttributes.ReparsePoint) == 0)
            .Select(file => new Package(file.Name, file.OpenRead, () => ArchiveAssetBackend.TryOpen(file.FullName))).ToArray();
        var path = FileSystemAssetSource.FindRelativeFile(data.FullName, ManifestPath)
            ?? FileSystemAssetSource.FindRelativeFile(data.FullName, "pre/qb/scripts/levels.qb");
        return new Install(Path.GetFileName(selected.ArchivePath), files, path is null ? null : new FileSystemAssetSource(path));
    }

    private static QbFile? ReadManifest(Install install, CancellationToken token)
    {
        if (install.Manifest is { } source) return ScriptAssetParser.ParseQb(source, token);
        var candidates = install.Packages.Where(package => Same(package.Name, "qb.pre")).Take(2).ToArray();
        if (candidates.Length != 1) return null;
        var qb = candidates[0].OpenArchive();
        using var owner = qb?.FileSystem;
        return qb is not null && FindUnique(qb.Entries, ManifestPath) is { } member
            ? ScriptAssetParser.ParseQb(new ArchiveAssetSource(qb, member), token) : null;
    }

    private static IReadOnlyList<ArchiveEntry> ReadTable(Package package) => ReadTable(package.OpenTable);

    internal static IReadOnlyList<ArchiveEntry> ReadTable(Func<Stream> open)
    {
        using var buffered = new BufferedStream(open());
        return CompressedPreArchive.IsCompressedPre(buffered)
            ? CompressedPreArchive.GetFileList(buffered) : PreArchive.GetFileList(buffered);
    }

    internal static ArchiveEntry? FindUnique(IReadOnlyList<ArchiveEntry> entries, string path)
    {
        ArchiveEntry? match = null;
        foreach (var entry in entries)
        {
            if (!Same(Normalize(entry.FullName), path)) continue;
            if (match is not null) throw new InvalidDataException($"Ambiguous THPS3 package member '{path}'.");
            match = entry;
        }
        return match;
    }

    internal static bool IsPackagedPre(string path) => path.StartsWith("pre/", StringComparison.OrdinalIgnoreCase) &&
        path.IndexOf('/', 4) < 0 && path.EndsWith(".pre", StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
    private static bool Same(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
    private sealed record Install(string SelectedName, Package[] Packages, AssetSource? Manifest);
    private sealed record Package(string Name, Func<Stream> OpenTable, Func<ArchiveAssetBackend?> OpenArchive);
}
