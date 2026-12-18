using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Locates the manifest's exact level and sky paths across the runtime PREs of one THPS3 PS2 disc.</summary>
internal static class Thps3Ps2LevelPackages
{
    private const string ManifestPath = "Scripts/levels.qb";
    private const string LightsPath = "Scripts/lights.qb";

    /// <summary>
    ///     Borrows the selected package and reads optional nodes once for both callbacks.
    ///     Parsed nodes are detached; sky sources are borrowed only during their callback.
    /// </summary>
    internal static Thps3Ps2LevelManifest.Entry? Read(ArchiveAssetSource source, Action<ArchiveAssetSource> readSky,
        CancellationToken token, Action<Thps3Ps2ParkRestart>? readRestart = null, Action<QbFile>? readNodes = null,
        Action<Thps3Ps2ParkLighting>? readLighting = null, Action<IReadOnlyList<QbFile>>? readScripts = null,
        Action<Func<ArchiveAssetBackend?>>? readModels = null)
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
        var qb = ReadRuntimeScript(install, ManifestPath, token);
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
            readScripts?.Invoke(ReadRuntimeScripts(install, token));

            // The models that the nodes name are in the same package as the nodes.
            readModels?.Invoke(nodePackage.OpenArchive);
        }
        if (readLighting is not null && RenderWareBspNativeSource.IsFoundryLoad(level.LevelAssetPath, level.SkyAssetPath))
        {
            var lighting = ReadLighting(install, level, qb, token);
            if (lighting is not null)
            {
                readLighting(lighting);
            }
        }
        token.ThrowIfCancellationRequested();
        return level;
    }

    private static Thps3Ps2ParkLighting? ReadLighting(Install install, Thps3Ps2LevelManifest.Entry level,
        QbFile manifest, CancellationToken token)
    {
        try
        {
            return ReadRuntimeScript(install, LightsPath, token) is { } lights
                ? Thps3Ps2ParkLighting.Read(manifest, level.LoadScriptName, lights, token) : null;
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return null;
        }
    }

    internal static Thps3Ps2ParkLighting? ReadExpandedLighting(Thps3Ps2LevelManifest.Resolved resolved,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var level = resolved.ManifestEntry;
        if (!RenderWareBspNativeSource.IsFoundryLoad(level.LevelAssetPath, level.SkyAssetPath) ||
            Thps3Ps2ParkPaths.DataForAsset(resolved.ManifestPath) is not { } data)
        {
            return null;
        }
        try
        {
            var source = FindExpandedScript(data, LightsPath);
            var lights = source is not null ? ScriptAssetParser.ParseQb(source, token) :
                ReadPhysicalScriptPackage(data, LightsPath, token);
            if (lights is null)
            {
                return null;
            }
            var manifest = ScriptAssetParser.ParseQb(new FileSystemAssetSource(resolved.ManifestPath), token);
            return Thps3Ps2ParkLighting.Read(manifest, level.LoadScriptName, lights, token);
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return null;
        }
    }

    /// <summary>Identifies the loose script or physical PRE used by expanded Foundry lighting.</summary>
    internal static string? FindExpandedLightingOwner(string data) =>
        FindExpandedScript(data, LightsPath)?.FileSystemPath ??
        FileSystemAssetSource.FindRelativeFile(data, Thps3Ps2ParkPaths.PackedManifest);

    private static QbFile? ReadPhysicalScriptPackage(string data, string member, CancellationToken token)
    {
        if (FileSystemAssetSource.FindRelativeFile(data, Thps3Ps2ParkPaths.PackedManifest) is not { } path)
        {
            return null;
        }

        return Thps3Ps2ParkCatalog.ReadOwnedScript(ArchiveAssetBackend.TryOpen(path), member, ScriptAssetParser.ParseQb, token);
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
            return new Install(selectedPath[4..], packages, member => FindUnique(wad.Entries, member) is { } original
                ? new ArchiveAssetSource(wad, original) : null);
        }
        var pre = new FileInfo(selected.ArchivePath).Directory;
        if (selected.FileSystem.Parent is not null || pre?.Parent is not { } data ||
            !Same(pre.Name, "pre") || !Same(data.Name, "SKATE3")) return null;
        var files = pre.EnumerateFiles().Where(file => Same(file.Extension, ".pre") &&
                                                        (file.Attributes & FileAttributes.ReparsePoint) == 0)
            .Select(file => new Package(file.Name, file.OpenRead, () => ArchiveAssetBackend.TryOpen(file.FullName))).ToArray();
        return new Install(Path.GetFileName(selected.ArchivePath), files,
            member => FindExpandedScript(data.FullName, member));
    }

    private static AssetSource? FindExpandedScript(string data, string path)
    {
        var file = FileSystemAssetSource.FindRelativeFile(data, path)
            ?? FileSystemAssetSource.FindRelativeFile(data, $"pre/qb/{path}");
        return file is null ? null : new FileSystemAssetSource(file);
    }

    // The global scripts, from where the level list came.
    private static IReadOnlyList<QbFile> ReadRuntimeScripts(Install install, CancellationToken token)
    {
        try
        {
            if (install.FindScript(ManifestPath) is { } list)
            {
                return Thps3Ps2LevelScripts.ReadBeside(list, token);
            }

            var candidates = install.Packages.Where(package => Same(package.Name, "qb.pre")).Take(2).ToArray();
            return candidates.Length == 1 ? Thps3Ps2LevelScripts.ReadPackage(candidates[0].OpenArchive(), token) : [];
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return [];
        }
    }

    private static QbFile? ReadRuntimeScript(Install install, string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (install.FindScript(path) is { } source) return ScriptAssetParser.ParseQb(source, token);
        var candidates = install.Packages.Where(package => Same(package.Name, "qb.pre")).Take(2).ToArray();
        if (candidates.Length != 1) return null;
        return Thps3Ps2ParkCatalog.ReadOwnedScript(candidates[0].OpenArchive(), path, ScriptAssetParser.ParseQb, token);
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
    private sealed record Install(string SelectedName, Package[] Packages, Func<string, AssetSource?> FindScript);
    private sealed record Package(string Name, Func<Stream> OpenTable, Func<ArchiveAssetBackend?> OpenArchive);
}
