using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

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
    private const string SceneSuffix = ".geom.ps2";
    private const string LevelsManifestName = "levels.qb";
    private const string MenuManifestName = "gamemenu_levelselect.qb";

    private static readonly uint LevelSelectMenuKey =
        QbChecksum.HashLower("level_select_menu_level_info");

    private static readonly uint LevelKey = QbChecksum.HashLower("level");
    private static readonly uint DevkitOnlyKey = QbChecksum.HashLower("DEVKIT_ONLY");
    private static readonly uint ScenePreKey = QbChecksum.HashLower("scnpre");
    private static readonly uint CollisionPreKey = QbChecksum.HashLower("colpre");

    private static readonly IReadOnlyDictionary<uint, (string Name, MenuEntryKind Kind, string? Level)>
        ExpectedMenuEntries = BuildExpectedMenuEntries();

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>
    ///     Classifies the immediate <c>DATAP/levels/owner</c> GEOM tree without
    ///     reading either manifest. This deliberately includes authored skies,
    ///     editor data, and other non-owner controls so callers can terminally
    ///     reject a failed THUG2 ownership check instead of falling through to a
    ///     permissive same-stem heuristic.
    /// </summary>
    internal static bool IsCanonicalLevelTreeScenePath(string scenePath)
    {
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            return false;
        }

        try
        {
            return TryDescribeCanonicalScenePath(
                Path.GetFullPath(scenePath),
                out _,
                out _,
                out _,
                out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Returns true when a structurally canonical loose-tree path also sits
    ///     beneath a THUG2-shaped manifest root. One surviving manifest
    ///     is enough to identify a damaged shipping root so collision callers can
    ///     reject it terminally; a context-free custom DATAP/levels tree remains
    ///     eligible for the ordinary exact-stem companion behavior.
    /// </summary>
    internal static bool HasCanonicalManifestAnchor(
        string scenePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(scenePath))
        {
            return false;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryDescribeCanonicalScenePath(
                    Path.GetFullPath(scenePath),
                    out var dataRoot,
                    out _,
                    out _,
                    out _)
                || !Directory.Exists(dataRoot))
            {
                return false;
            }

            foreach (var scriptsDirectory in Directory.EnumerateDirectories(dataRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Path.GetFileName(scriptsDirectory).Equals(
                        "scripts", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var gameDirectory in Directory.EnumerateDirectories(scriptsDirectory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Path.GetFileName(gameDirectory).Equals(
                            "game", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (HasChildFileNamed(
                            gameDirectory, LevelsManifestName, cancellationToken))
                    {
                        return true;
                    }

                    foreach (var menuDirectory in Directory.EnumerateDirectories(gameDirectory))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (Path.GetFileName(menuDirectory).Equals(
                                "menu", StringComparison.OrdinalIgnoreCase)
                            && HasChildFileNamed(
                                menuDirectory, MenuManifestName, cancellationToken))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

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
            if (!TryDescribeCanonicalScenePath(
                    fullScenePath,
                    out var dataRoot,
                    out var levelsDirectory,
                    out var levelStem,
                    out var isNetworkVariant))
            {
                return false;
            }

            var scriptsDirectory = FindUniqueChildDirectory(
                dataRoot, "scripts", cancellationToken);
            var gameDirectory = scriptsDirectory == null
                ? null
                : FindUniqueChildDirectory(scriptsDirectory, "game", cancellationToken);
            var levelsManifestPath = gameDirectory == null
                ? null
                : FindUniqueChildFile(
                    gameDirectory, LevelsManifestName, cancellationToken);
            var menuDirectory = gameDirectory == null
                ? null
                : FindUniqueChildDirectory(gameDirectory, "menu", cancellationToken);
            var menuManifestPath = menuDirectory == null
                ? null
                : FindUniqueChildFile(
                    menuDirectory, MenuManifestName, cancellationToken);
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
            var expectedMain = FindUniqueScene(
                levelsDirectory,
                selected.LevelName,
                isNetworkVariant,
                cancellationToken);
            if (expectedMain == null || !PathsEqual(expectedMain, fullScenePath))
            {
                return false;
            }

            var skyPath = FindUniqueScene(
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
            if (!TryDescribeCanonicalArchiveScene(
                    source,
                    out var levelStem,
                    out var isNetworkVariant))
            {
                return false;
            }

            var backend = source.Backend;
            var levelsManifest = FindUniqueArchiveEntry(
                backend.Entries,
                "scripts/game/levels.qb",
                cancellationToken);
            var menuManifest = FindUniqueArchiveEntry(
                backend.Entries,
                "scripts/game/menu/gamemenu_levelselect.qb",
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
            var expectedMainPath = ArchiveScenePath(
                selected.LevelName, isNetworkVariant);
            var expectedMain = FindUniqueArchiveEntry(
                backend.Entries, expectedMainPath, cancellationToken);
            if (expectedMain == null || !ReferenceEquals(expectedMain, source.Entry))
            {
                return false;
            }

            var skyPath = ArchiveScenePath(selected.SkyName, false);
            var sky = FindUniqueArchiveEntry(
                backend.Entries, skyPath, cancellationToken);
            if (sky == null)
            {
                return false;
            }

            resolved = new Resolved(
                selected,
                NormalizeArchivePath(levelsManifest.FullName),
                NormalizeArchivePath(menuManifest.FullName),
                NormalizeArchivePath(expectedMain.FullName),
                NormalizeArchivePath(sky.FullName),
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

    /// <summary>
    ///     Parses and classifies the one shipping menu array. The expected set is
    ///     exact: fifteen static level loaders, two developer-only loaders, and
    ///     the dynamic created-park loader.
    /// </summary>
    internal static bool TryParseMenu(
        QbFile qb,
        out IReadOnlyList<MenuEntry> entries,
        CancellationToken cancellationToken = default)
    {
        entries = [];
        ArgumentNullException.ThrowIfNull(qb);
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasSingleTerminalEof(qb))
        {
            return false;
        }

        var globals = qb.Items
            .Where(item => item.Kind == QbItemKind.Global
                           && item.NameChecksum == LevelSelectMenuKey)
            .Take(2)
            .ToArray();
        if (globals.Length != 1)
        {
            return false;
        }

        var item = globals[0];
        var tokens = qb.Tokens;
        var start = item.StartTokenIndex;
        if (start < 0 || start + 2 >= tokens.Count
                      || tokens[start].Type != QbTokenType.Name
                      || tokens[start].NameChecksum != LevelSelectMenuKey
                      || tokens[start + 1].Type != QbTokenType.Equals)
        {
            return false;
        }

        var arrayStart = SkipLineTerminators(tokens, start + 2);
        if (arrayStart >= tokens.Count
            || tokens[arrayStart].Type != QbTokenType.StartArray
            || !TryFindContainerEnd(tokens, arrayStart, out var arrayEnd))
        {
            return false;
        }

        var itemLimit = Math.Min(item.EndTokenIndex, tokens.Count);
        if (arrayEnd >= itemLimit)
        {
            return false;
        }

        for (var trailing = arrayEnd + 1; trailing < itemLimit; trailing++)
        {
            if (!IsLineTerminator(tokens[trailing].Type))
            {
                return false;
            }
        }

        var parsed = new List<MenuEntry>();
        var seenLoaders = new HashSet<uint>();
        var index = SkipLineTerminators(tokens, arrayStart + 1);
        while (index < arrayEnd)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tokens[index].Type != QbTokenType.StartStruct
                || !TryFindContainerEnd(tokens, index, out var structureEnd)
                || structureEnd >= arrayEnd
                || !TryReadMenuEntry(
                    qb, index, structureEnd, out var entry))
            {
                return false;
            }

            if (!seenLoaders.Add(entry.LoadScriptChecksum))
            {
                return false;
            }

            parsed.Add(entry);
            index = SkipLineTerminators(tokens, structureEnd + 1);
        }

        if (index != arrayEnd
            || parsed.Count != ExpectedMenuEntries.Count
            || seenLoaders.Count != ExpectedMenuEntries.Count
            || parsed.Count(static entry => entry.Kind == MenuEntryKind.Shipping) != 15
            || parsed.Count(static entry => entry.Kind == MenuEntryKind.DeveloperOnly) != 2
            || parsed.Count(static entry => entry.Kind == MenuEntryKind.Dynamic) != 1)
        {
            return false;
        }

        entries = parsed;
        return true;
    }

    /// <summary>
    ///     Intersects semantically valid level structures with the exact shipping
    ///     menu set and retains the two PRE ownership fields from each structure.
    /// </summary>
    internal static bool TryBuildEntries(
        QbFile levelsQb,
        QbFile menuQb,
        out IReadOnlyList<Entry> entries,
        CancellationToken cancellationToken = default)
    {
        entries = [];
        ArgumentNullException.ThrowIfNull(levelsQb);
        ArgumentNullException.ThrowIfNull(menuQb);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ThugPs2LevelManifest.TryParse(
                levelsQb,
                out var levelDefinitions,
                out var editorAlternatives,
                cancellationToken)
            || levelDefinitions.Count != 19
            || editorAlternatives.Count != 5
            || !TryParseMenu(menuQb, out var menuEntries, cancellationToken))
        {
            return false;
        }

        var selected = new List<Entry>(15);
        foreach (var menuEntry in menuEntries.Where(static entry =>
                     entry.Kind == MenuEntryKind.Shipping))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = levelDefinitions
                .Where(definition => definition.LoadScriptChecksum
                                     == menuEntry.LoadScriptChecksum)
                .Take(2)
                .ToArray();
            if (matches.Length != 1
                || !ExpectedMenuEntries.TryGetValue(
                    menuEntry.LoadScriptChecksum, out var expected)
                || expected.Level == null)
            {
                return false;
            }

            var definition = matches[0];
            if (!definition.LevelName.Equals(
                    expected.Level, StringComparison.OrdinalIgnoreCase)
                || !definition.StructureName.Equals(
                    "Level_" + expected.Level, StringComparison.OrdinalIgnoreCase)
                || !definition.LoadScriptName.Equals(
                    expected.Name, StringComparison.OrdinalIgnoreCase)
                || definition.SkyName == null
                || !definition.SkyName.Equals(
                    expected.Level + "_Sky", StringComparison.OrdinalIgnoreCase)
                || definition.OuterShellName != null
                || !TryReadPreOwnership(
                    levelsQb,
                    definition.StructureChecksum,
                    out var scenePre,
                    out var collisionPre)
                || !scenePre.Equals(
                    expected.Level + "scn.pre", StringComparison.OrdinalIgnoreCase)
                || !collisionPre.Equals(
                    expected.Level + "col.pre", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            selected.Add(new Entry(
                definition.StructureChecksum,
                definition.StructureName,
                definition.LoadScriptChecksum,
                definition.LoadScriptName,
                definition.LevelName,
                definition.SkyName,
                scenePre,
                collisionPre));
        }

        if (selected.Count != 15
            || selected.Select(static entry => entry.LevelName)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != 15)
        {
            return false;
        }

        entries = selected;
        return true;
    }

    private static bool TryReadMenuEntry(
        QbFile qb,
        int start,
        int end,
        out MenuEntry entry)
    {
        entry = null!;
        uint? loadScript = null;
        var sawDevkitOnly = false;
        var depth = 1;
        for (var index = start + 1; index < end; index++)
        {
            var token = qb.Tokens[index];
            if (token.Type is QbTokenType.StartStruct or QbTokenType.StartArray)
            {
                depth++;
                continue;
            }

            if (token.Type is QbTokenType.EndStruct or QbTokenType.EndArray)
            {
                if (--depth < 1)
                {
                    return false;
                }

                continue;
            }

            if (depth != 1 || token.Type != QbTokenType.Name)
            {
                continue;
            }

            var hasEquals = index + 1 < end
                            && qb.Tokens[index + 1].Type == QbTokenType.Equals;
            if (token.NameChecksum == DevkitOnlyKey && !hasEquals)
            {
                if (sawDevkitOnly)
                {
                    return false;
                }

                sawDevkitOnly = true;
                continue;
            }

            if (token.NameChecksum != LevelKey)
            {
                continue;
            }

            if (!hasEquals || loadScript != null || index + 2 >= end
                || qb.Tokens[index + 2].Type is not (QbTokenType.Name or QbTokenType.Enum))
            {
                return false;
            }

            loadScript = qb.Tokens[index + 2].NameChecksum;
        }

        if (depth != 1 || loadScript == null
                       || !ExpectedMenuEntries.TryGetValue(loadScript.Value, out var expected)
                       || expected.Kind == MenuEntryKind.DeveloperOnly != sawDevkitOnly)
        {
            return false;
        }

        var resolvedName = qb.ResolveName(loadScript.Value);
        if (!resolvedName.Equals(expected.Name, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        entry = new MenuEntry(loadScript.Value, expected.Name, expected.Kind);
        return true;
    }

    private static bool TryReadPreOwnership(
        QbFile qb,
        uint structureChecksum,
        out string scenePre,
        out string collisionPre)
    {
        scenePre = string.Empty;
        collisionPre = string.Empty;
        var structures = qb.Items
            .Where(item => item.Kind == QbItemKind.Global
                           && item.NameChecksum == structureChecksum)
            .Take(2)
            .ToArray();
        if (structures.Length != 1)
        {
            return false;
        }

        var start = structures[0].StartTokenIndex;
        if (start < 0 || start + 2 >= qb.Tokens.Count
                      || qb.Tokens[start].Type != QbTokenType.Name
                      || qb.Tokens[start + 1].Type != QbTokenType.Equals)
        {
            return false;
        }

        var containerStart = SkipLineTerminators(qb.Tokens, start + 2);
        if (containerStart >= qb.Tokens.Count
            || qb.Tokens[containerStart].Type != QbTokenType.StartStruct
            || !TryFindContainerEnd(qb.Tokens, containerStart, out var containerEnd))
        {
            return false;
        }

        var depth = 1;
        var sawScenePre = false;
        var sawCollisionPre = false;
        for (var index = containerStart + 1; index < containerEnd; index++)
        {
            var token = qb.Tokens[index];
            if (token.Type is QbTokenType.StartStruct or QbTokenType.StartArray)
            {
                depth++;
                continue;
            }

            if (token.Type is QbTokenType.EndStruct or QbTokenType.EndArray)
            {
                if (--depth < 1)
                {
                    return false;
                }

                continue;
            }

            if (depth != 1 || token.Type != QbTokenType.Name
                           || (token.NameChecksum != ScenePreKey
                               && token.NameChecksum != CollisionPreKey))
            {
                continue;
            }

            var key = token.NameChecksum;

            if (index + 2 >= containerEnd
                || qb.Tokens[index + 1].Type != QbTokenType.Equals
                || qb.Tokens[index + 2].Type is not (QbTokenType.String or QbTokenType.LocalString)
                || string.IsNullOrWhiteSpace(qb.Tokens[index + 2].StringValue))
            {
                return false;
            }

            if (key == ScenePreKey)
            {
                if (sawScenePre)
                {
                    return false;
                }

                sawScenePre = true;
                scenePre = qb.Tokens[index + 2].StringValue!;
            }
            else
            {
                if (sawCollisionPre)
                {
                    return false;
                }

                sawCollisionPre = true;
                collisionPre = qb.Tokens[index + 2].StringValue!;
            }
        }

        return depth == 1 && sawScenePre && sawCollisionPre;
    }

    private static bool TryDescribeCanonicalArchiveScene(
        ArchiveAssetSource source,
        out string levelStem,
        out bool isNetworkVariant)
    {
        levelStem = string.Empty;
        isNetworkVariant = false;
        if (source.Backend.Type != ArchiveAssetType.Wad
            || source.Backend.FileSystem.NestingDepth != 0
            || !Path.GetFileName(source.Backend.ArchivePath)
                .Equals("DATAP.WAD", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = NormalizeArchivePath(source.Entry.FullName)
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3
               && parts[0].Equals("levels", StringComparison.OrdinalIgnoreCase)
               && TryStripSceneSuffix(parts[2], out levelStem, out isNetworkVariant)
               && parts[1].Equals(levelStem, StringComparison.OrdinalIgnoreCase);
    }

    private static string ArchiveScenePath(string assetName, bool isNetworkVariant)
    {
        return $"levels/{assetName}/{assetName}" +
               (isNetworkVariant ? "_net" : string.Empty) + SceneSuffix;
    }

    private static ArchiveEntry? FindUniqueArchiveEntry(
        IEnumerable<ArchiveEntry> entries,
        string expectedPath,
        CancellationToken cancellationToken)
    {
        ArchiveEntry? match = null;
        var normalizedExpected = NormalizeArchivePath(expectedPath);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!NormalizeArchivePath(entry.FullName).Equals(
                    normalizedExpected, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match != null)
            {
                return null;
            }

            match = entry;
        }

        return match;
    }

    private static string NormalizeArchivePath(string value)
    {
        return value.Replace('\\', '/').Trim('/');
    }

    private static bool TryDescribeCanonicalScenePath(
        string fullScenePath,
        out string dataRoot,
        out string levelsDirectory,
        out string levelStem,
        out bool isNetworkVariant)
    {
        dataRoot = string.Empty;
        levelsDirectory = string.Empty;
        levelStem = string.Empty;
        isNetworkVariant = false;
        if (!TryStripSceneSuffix(
                Path.GetFileName(fullScenePath), out levelStem, out isNetworkVariant))
        {
            return false;
        }

        var ownerDirectory = Path.GetDirectoryName(fullScenePath);
        var candidateLevels = ownerDirectory == null
            ? null
            : Path.GetDirectoryName(ownerDirectory);
        var candidateDataRoot = candidateLevels == null
            ? null
            : Path.GetDirectoryName(candidateLevels);
        if (ownerDirectory == null || candidateLevels == null || candidateDataRoot == null
            || !Path.GetFileName(ownerDirectory).Equals(
                levelStem, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(candidateLevels).Equals(
                "levels", StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(candidateDataRoot).Equals(
                "DATAP", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        dataRoot = candidateDataRoot;
        levelsDirectory = candidateLevels;
        return true;
    }

    private static bool HasExactRawEnvelope(byte[] bytes, int expectedLength)
    {
        return bytes.Length == expectedLength
               && !QbSectionParser.IsSectionedQb(bytes)
               && bytes[^1] == (byte)QbTokenType.EndOfFile;
    }

    private static bool HasExactLevelsEnvelope(QbFile qb, int byteLength)
    {
        return qb.ScriptCount == 33
               && qb.GlobalCount == 97
               && HasExactParsedEnvelope(qb, byteLength);
    }

    private static bool HasExactMenuEnvelope(QbFile qb, int byteLength)
    {
        return qb.ScriptCount == 64
               && qb.GlobalCount == 27
               && HasExactParsedEnvelope(qb, byteLength);
    }

    private static bool HasExactParsedEnvelope(QbFile qb, int byteLength)
    {
        return HasSingleTerminalEof(qb)
               && qb.Tokens[^1].Offset == byteLength - 1;
    }

    private static bool HasSingleTerminalEof(QbFile qb)
    {
        return qb.Tokens.Count > 0
               && qb.Tokens[^1].Type == QbTokenType.EndOfFile
               && qb.Tokens.Take(qb.Tokens.Count - 1)
                   .All(static token => token.Type != QbTokenType.EndOfFile);
    }

    private static string? FindUniqueScene(
        string levelsDirectory,
        string assetName,
        bool isNetworkVariant,
        CancellationToken cancellationToken)
    {
        var directory = FindUniqueChildDirectory(
            levelsDirectory, assetName, cancellationToken);
        var fileName = assetName
                       + (isNetworkVariant ? "_net" : string.Empty)
                       + SceneSuffix;
        return directory == null
            ? null
            : FindUniqueChildFile(directory, fileName, cancellationToken);
    }

    private static string? FindUniqueChildDirectory(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        return SelectUniqueOwnedPath(
            Directory.EnumerateDirectories(directory), name, cancellationToken);
    }

    private static string? FindUniqueChildFile(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        return SelectUniqueOwnedPath(
            Directory.EnumerateFiles(directory), name, cancellationToken);
    }

    private static bool HasChildFileNamed(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static string? SelectUniqueOwnedPath(
        IEnumerable<string> candidates,
        string name,
        CancellationToken cancellationToken = default)
    {
        string? match = null;
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Path.GetFileName(candidate).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (match != null)
            {
                return null;
            }

            match = candidate;
        }

        return match;
    }

    private static bool TryFindContainerEnd(
        IReadOnlyList<QbToken> tokens,
        int start,
        out int end)
    {
        end = -1;
        if (start < 0 || start >= tokens.Count
                      || tokens[start].Type is not (QbTokenType.StartStruct or QbTokenType.StartArray))
        {
            return false;
        }

        var stack = new Stack<QbTokenType>();
        stack.Push(tokens[start].Type == QbTokenType.StartStruct
            ? QbTokenType.EndStruct
            : QbTokenType.EndArray);
        for (var index = start + 1; index < tokens.Count; index++)
        {
            var type = tokens[index].Type;
            if (type is QbTokenType.StartStruct or QbTokenType.StartArray)
            {
                stack.Push(type == QbTokenType.StartStruct
                    ? QbTokenType.EndStruct
                    : QbTokenType.EndArray);
            }
            else if (type is QbTokenType.EndStruct or QbTokenType.EndArray)
            {
                if (stack.Count == 0 || stack.Pop() != type)
                {
                    return false;
                }

                if (stack.Count == 0)
                {
                    end = index;
                    return true;
                }
            }
            else if (type is QbTokenType.EndOfFile or QbTokenType.KeywordScript
                     or QbTokenType.KeywordEndScript)
            {
                return false;
            }
        }

        return false;
    }

    private static int SkipLineTerminators(IReadOnlyList<QbToken> tokens, int index)
    {
        while (index < tokens.Count && IsLineTerminator(tokens[index].Type))
        {
            index++;
        }

        return index;
    }

    private static bool IsLineTerminator(QbTokenType type)
    {
        return type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber;
    }

    private static bool TryStripSceneSuffix(
        string fileName,
        out string levelStem,
        out bool isNetworkVariant)
    {
        levelStem = string.Empty;
        isNetworkVariant = false;
        if (fileName.Length <= SceneSuffix.Length
            || !fileName.EndsWith(SceneSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        levelStem = fileName[..^SceneSuffix.Length];
        const string netSuffix = "_net";
        if (levelStem.EndsWith(netSuffix, StringComparison.OrdinalIgnoreCase))
        {
            levelStem = levelStem[..^netSuffix.Length];
            isNetworkVariant = true;
        }

        return IsIdentifier(levelStem);
    }

    private static bool IsIdentifier(string value)
    {
        return !string.IsNullOrWhiteSpace(value)
               && value.Length <= 128
               && value.All(static character =>
                   char.IsAsciiLetterOrDigit(character) || character == '_');
    }

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), PathComparison);
    }

    private static IReadOnlyDictionary<uint, (string Name, MenuEntryKind Kind, string? Level)>
        BuildExpectedMenuEntries()
    {
        var entries = new Dictionary<uint, (string, MenuEntryKind, string?)>();
        foreach (var level in new[]
                 {
                     "TR", "BO", "BA", "BE", "AU", "NO", "ST", "SE",
                     "SE2", "SC", "PH", "DJ", "LA", "CA", "AP"
                 })
        {
            Add("Load_" + level, MenuEntryKind.Shipping, level);
        }

        Add("Load_Default", MenuEntryKind.DeveloperOnly, null);
        Add("Load_TestLevel", MenuEntryKind.DeveloperOnly, null);
        Add("load_sk5ed_gameplay", MenuEntryKind.Dynamic, null);
        return entries;

        void Add(string name, MenuEntryKind kind, string? level)
        {
            if (!entries.TryAdd(QbChecksum.HashLower(name), (name, kind, level)))
            {
                throw new InvalidOperationException($"Duplicate THUG2 menu checksum for {name}");
            }
        }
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
        uint StructureChecksum,
        string StructureName,
        uint LoadScriptChecksum,
        string LoadScriptName,
        string LevelName,
        string SkyName,
        string ScenePreName,
        string CollisionPreName);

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
