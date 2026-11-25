using NeversoftMultitool.Core.Formats.Qb;
using LevelPaths = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Thug2Ps2LevelPaths;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     Resolves Tony Hawk's Underground 2 PS2's extracted or root-WAD authored
///     main/sky ownership. The shipping level definitions alone include developer,
///     frontend, and park-editor entries, so ownership is the strict
///     intersection of <c>DATAP/scripts/game/levels.qb</c> and the shipping
///     entries in <c>gamemenu_levelselect.qb</c>.
/// </summary>
internal static class Thug2Ps2LevelManifest
{
    internal const int ShippingLevelsManifestLength = 39_665;
    internal const int ShippingMenuManifestLength = 55_900;
    internal const string MenuManifestArchivePath = "scripts/game/menu/gamemenu_levelselect.qb";

    internal static bool IsCanonicalLevelTreeScenePath(string scenePath) =>
        LevelPaths.IsCanonicalLevelTreeScenePath(scenePath);

    internal static bool HasCanonicalManifestAnchor(string scenePath, CancellationToken cancellationToken = default) =>
        LevelPaths.HasCanonicalManifestAnchor(scenePath, cancellationToken);

    internal static string? SelectUniqueOwnedPath(IEnumerable<string> candidates, string name,
        CancellationToken cancellationToken = default) => LevelPaths.SelectUniqueOwnedPath(candidates, name, cancellationToken);

    /// <summary>
    ///     Resolves a canonical shipping owner from either the extracted
    ///     <c>DATAP</c> tree or a direct member of the root <c>DATAP.WAD</c>.
    ///     Archive ownership is path-exact; the archive-wide basename fallback
    ///     is never consulted.
    /// </summary>
    internal static bool TryResolve(
        AssetSource source,
        out Resolved? resolved,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        resolved = null;
        if (source.FileSystemPath is { } scenePath)
        {
            return TryResolve(scenePath, out resolved, cancellationToken);
        }

        return source is ArchiveAssetSource archive
               && TryResolveArchive(archive, out resolved, cancellationToken);
    }

    /// <summary>
    ///     Resolves only one of the fifteen static shipping level owners. Both
    ///     ordinary and <c>_net</c> mains use the unsuffixed authored sky; the
    ///     adjacent <c>_sky_net</c> files are never selected.
    /// </summary>
    internal static bool TryResolve(
        string scenePath,
        out Resolved? resolved,
        CancellationToken cancellationToken = default)
    {
        resolved = null;
        if (string.IsNullOrWhiteSpace(scenePath) || !File.Exists(scenePath))
        {
            return false;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fullScenePath = Path.GetFullPath(scenePath);
            if (!LevelPaths.TryDescribeCanonicalScenePath(
                    fullScenePath,
                    out var dataRoot,
                    out var levelsDirectory,
                    out var levelStem,
                    out var isNetworkVariant))
            {
                return false;
            }

            var (levelsManifestPath, menuManifestPath) = LevelPaths.FindManifests(dataRoot, cancellationToken);
            if (levelsManifestPath == null || menuManifestPath == null)
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var levelsBytes = File.ReadAllBytes(levelsManifestPath);
            cancellationToken.ThrowIfCancellationRequested();
            var menuBytes = File.ReadAllBytes(menuManifestPath);
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseShippingEntries(
                    levelsBytes,
                    Path.GetFileName(levelsManifestPath),
                    menuBytes,
                    Path.GetFileName(menuManifestPath),
                    out var entries,
                    cancellationToken))
            {
                return false;
            }

            var matches = entries
                .Where(entry => entry.LevelName.Equals(
                    levelStem, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();
            if (matches.Length != 1)
            {
                return false;
            }

            var selected = matches[0];
            var expectedMain = LevelPaths.FindUniqueScene(
                levelsDirectory,
                selected.LevelName,
                isNetworkVariant,
                cancellationToken);
            if (expectedMain == null || !LevelPaths.PathsEqual(expectedMain, fullScenePath))
            {
                return false;
            }

            var skyPath = LevelPaths.FindUniqueScene(
                levelsDirectory, selected.SkyName, false, cancellationToken);
            if (skyPath == null)
            {
                return false;
            }

            resolved = new Resolved(
                selected,
                levelsManifestPath,
                menuManifestPath,
                expectedMain,
                skyPath,
                isNetworkVariant,
                new FileSystemAssetSource(expectedMain),
                new FileSystemAssetSource(skyPath));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException
                                       or NotSupportedException or OverflowException
                                       or IndexOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryResolveArchive(
        ArchiveAssetSource source,
        out Resolved? resolved,
        CancellationToken cancellationToken)
    {
        resolved = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!LevelPaths.TryDescribeCanonicalArchiveScene(
                    source,
                    out var levelStem,
                    out var isNetworkVariant))
            {
                return false;
            }

            var backend = source.Backend;
            var levelsManifest = LevelPaths.FindUniqueArchiveEntry(
                backend.Entries,
                "scripts/game/levels.qb",
                cancellationToken);
            var menuManifest = LevelPaths.FindUniqueArchiveEntry(
                backend.Entries,
                MenuManifestArchivePath,
                cancellationToken);
            if (levelsManifest == null || menuManifest == null)
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var levelsBytes = backend.ReadEntryBytes(levelsManifest);
            cancellationToken.ThrowIfCancellationRequested();
            var menuBytes = backend.ReadEntryBytes(menuManifest);
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseShippingEntries(
                    levelsBytes,
                    levelsManifest.Name,
                    menuBytes,
                    menuManifest.Name,
                    out var entries,
                    cancellationToken))
            {
                return false;
            }

            var matches = entries
                .Where(entry => entry.LevelName.Equals(
                    levelStem, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToArray();
            if (matches.Length != 1)
            {
                return false;
            }

            var selected = matches[0];
            var expectedMainPath = LevelPaths.ArchiveScenePath(
                selected.LevelName, isNetworkVariant);
            var expectedMain = LevelPaths.FindUniqueArchiveEntry(
                backend.Entries, expectedMainPath, cancellationToken);
            if (expectedMain == null || !ReferenceEquals(expectedMain, source.Entry))
            {
                return false;
            }

            var skyPath = LevelPaths.ArchiveScenePath(selected.SkyName, false);
            var sky = LevelPaths.FindUniqueArchiveEntry(
                backend.Entries, skyPath, cancellationToken);
            if (sky == null)
            {
                return false;
            }

            resolved = new Resolved(
                selected,
                LevelPaths.NormalizeArchivePath(levelsManifest.FullName),
                LevelPaths.NormalizeArchivePath(menuManifest.FullName),
                LevelPaths.NormalizeArchivePath(expectedMain.FullName),
                LevelPaths.NormalizeArchivePath(sky.FullName),
                isNetworkVariant,
                source,
                new ArchiveAssetSource(backend, sky));
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException
                                       or NotSupportedException or OverflowException
                                       or KeyNotFoundException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>Reads the two original scripts once and returns their shared definitions in menu order.</summary>
    internal static bool TryReadCatalogDefinitions(
        AssetSource levels, AssetSource menu, out IReadOnlyList<ThugPs2LevelManifest.Entry> definitions,
        CancellationToken cancellationToken)
    {
        definitions = [];
        if (ReadScript(levels, ShippingLevelsManifestLength) is not { } levelsBytes
            || ReadScript(menu, ShippingMenuManifestLength) is not { } menuBytes
            || !TryParseShippingEntries(levelsBytes, levels.EntryName, menuBytes, menu.EntryName,
                out var entries, cancellationToken)) return false;
        definitions = entries.Select(entry => entry.Definition).ToArray();
        return true;

        byte[]? ReadScript(AssetSource source, int length)
        {
            using var stream = source.OpenRead(cancellationToken);
            if (stream.Length != length) return null;
            var bytes = new byte[length];
            stream.ReadExactly(bytes);
            return bytes;
        }
    }

    private static bool TryParseShippingEntries(
        byte[] levelsBytes,
        string levelsName,
        byte[] menuBytes,
        string menuName,
        out IReadOnlyList<Entry> entries,
        CancellationToken cancellationToken)
    {
        entries = [];
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasExactRawEnvelope(levelsBytes, ShippingLevelsManifestLength)
            || !HasExactRawEnvelope(menuBytes, ShippingMenuManifestLength))
        {
            return false;
        }

        var levelsQb = QbFile.ParseLegacyFastBranches(levelsBytes, levelsName);
        cancellationToken.ThrowIfCancellationRequested();
        var menuQb = QbFile.ParseLegacyFastBranches(menuBytes, menuName);
        cancellationToken.ThrowIfCancellationRequested();
        return HasExactLevelsEnvelope(levelsQb, levelsBytes.Length)
               && HasExactMenuEnvelope(menuQb, menuBytes.Length)
               && TryBuildEntries(
                   levelsQb, menuQb, out entries, cancellationToken);
    }

    internal static bool TryParseMenu(QbFile qb, out IReadOnlyList<MenuEntry> entries,
        CancellationToken cancellationToken = default) => Thug2Ps2LevelScripts.TryParseMenu(qb, out entries, cancellationToken);

    internal static bool TryBuildEntries(QbFile levelsQb, QbFile menuQb, out IReadOnlyList<Entry> entries,
        CancellationToken cancellationToken = default) =>
        Thug2Ps2LevelScripts.TryBuildEntries(levelsQb, menuQb, out entries, cancellationToken);

    private static bool HasExactRawEnvelope(byte[] bytes, int expectedLength)
    {
        return bytes.Length == expectedLength
               && !QbSectionParser.IsSectionedQb(bytes)
               && bytes[^1] == (byte)QbTokenType.EndOfFile;
    }

    private static bool HasExactLevelsEnvelope(QbFile qb, int byteLength)
    {
        return qb is { ScriptCount: 33, GlobalCount: 97 }
               && HasExactParsedEnvelope(qb, byteLength);
    }

    private static bool HasExactMenuEnvelope(QbFile qb, int byteLength)
    {
        return qb is { ScriptCount: 64, GlobalCount: 27 }
               && HasExactParsedEnvelope(qb, byteLength);
    }

    private static bool HasExactParsedEnvelope(QbFile qb, int byteLength)
    {
        return Thug2Ps2LevelScripts.HasSingleTerminalEof(qb)
               && qb.Tokens[^1].Offset == byteLength - 1;
    }

    internal enum MenuEntryKind
    {
        Shipping,
        DeveloperOnly,
        Dynamic
    }

    internal sealed record MenuEntry(
        uint LoadScriptChecksum,
        string LoadScriptName,
        MenuEntryKind Kind);

    internal sealed record Entry(
        ThugPs2LevelManifest.Entry Definition,
        string SkyName,
        string ScenePreName,
        string CollisionPreName)
    {
        public uint StructureChecksum => Definition.StructureChecksum;
        public string StructureName => Definition.StructureName;
        public uint LoadScriptChecksum => Definition.LoadScriptChecksum;
        public string LoadScriptName => Definition.LoadScriptName;
        public string LevelName => Definition.LevelName;
    }

    internal sealed record Resolved(
        Entry ManifestEntry,
        string LevelsManifestPath,
        string MenuManifestPath,
        string LevelScenePath,
        string SkyScenePath,
        bool IsNetworkVariant,
        AssetSource LevelSource,
        AssetSource SkySource);
}
