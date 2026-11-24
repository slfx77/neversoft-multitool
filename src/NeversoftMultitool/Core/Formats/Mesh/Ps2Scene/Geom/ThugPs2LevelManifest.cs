using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     Resolves Tony Hawk's Underground PS2's loose or root-WAD authored
///     main/sky ownership from the shipping
///     <c>SKATE5/Scripts/game/Levels.qb</c>.
///     The runtime applies <c>is_net</c> only to the main level scene; skies
///     and park-editor shells are loaded through their unsuffixed names.
/// </summary>
internal static class ThugPs2LevelManifest
{
    internal const int ShippingManifestLength = 32_365;
    private const string SceneSuffix = ".geom.ps2";
    private const string TextureSuffix = ".tex.ps2";
    internal const string ManifestArchivePath = "scripts/game/levels.qb";

    private static readonly uint StructureNameKey = QbChecksum.HashLower("structure_name");
    private static readonly uint LoadScriptKey = QbChecksum.HashLower("load_script");
    private static readonly uint LevelKey = QbChecksum.HashLower("level");
    private static readonly uint SkyKey = QbChecksum.HashLower("sky");
    private static readonly uint OuterShellKey = QbChecksum.HashLower("outer_shell");
    private static readonly uint DisplayNameKey = QbChecksum.HashLower("name");
    private static readonly uint LoadingScreenKey = QbChecksum.HashLower("loading_screen");
    private static readonly uint LoadLevelKey = QbChecksum.HashLower("load_level");
    private static readonly uint LoadSceneKey = QbChecksum.HashLower("loadscene");
    private static readonly uint LoadCollisionKey = QbChecksum.HashLower("loadcollision");
    private static readonly uint SceneKey = QbChecksum.HashLower("scene");
    private static readonly uint IsNetKey = QbChecksum.HashLower("is_net");
    private static readonly uint IsDictionaryKey = QbChecksum.HashLower("is_dictionary");
    private static readonly uint NoSuperSectorsKey = QbChecksum.HashLower("no_supersectors");
    private static readonly uint ParkEditorKey = QbChecksum.HashLower("park_editor");
    private static readonly uint EditorDefaultsKey = QbChecksum.HashLower("Level_sk5ed_defaults");

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    ///     Resolves a canonical shipping owner from either the loose
    ///     <c>SKATE5</c> tree or a direct member of the root <c>SKATE5.WAD</c>.
    ///     Archive ownership is full-path exact and never consults a basename
    ///     fallback.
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
    ///     Resolves only a direct, uniquely owned main from the canonical loose
    ///     <c>SKATE5/Levels/name</c> tree. It never searches a build for another
    ///     manifest, uses PRE contents to establish scene ownership, treats MTX's
    ///     nested SKATE5 tree as this game, substitutes a network variant, or
    ///     guesses a sky by basename. After scene ownership is proven, exact
    ///     extracted PRE paths may independently provide optional dictionaries.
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
            if (!TryStripSceneSuffix(
                    Path.GetFileName(fullScenePath),
                    out var levelStem,
                    out var isNetworkVariant))
            {
                return false;
            }

            var ownerDirectory = Path.GetDirectoryName(fullScenePath);
            var levelsDirectory = ownerDirectory == null ? null : Path.GetDirectoryName(ownerDirectory);
            var skate5Root = levelsDirectory == null ? null : Path.GetDirectoryName(levelsDirectory);
            var buildRoot = skate5Root == null ? null : Path.GetDirectoryName(skate5Root);
            if (ownerDirectory == null || levelsDirectory == null || skate5Root == null
                || !Path.GetFileName(ownerDirectory).Equals(levelStem, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(levelsDirectory).Equals("Levels", StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(skate5Root).Equals("SKATE5", StringComparison.OrdinalIgnoreCase)
                || buildRoot == null
                || Path.GetFileName(buildRoot).Equals("MTX", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var scriptsDirectory = FindUniqueChildDirectory(
                skate5Root, "Scripts", cancellationToken);
            var gameDirectory = scriptsDirectory == null
                ? null
                : FindUniqueChildDirectory(scriptsDirectory, "game", cancellationToken);
            var manifestPath = gameDirectory == null
                ? null
                : FindUniqueChildFile(gameDirectory, "Levels.qb", cancellationToken);
            if (manifestPath == null)
            {
                return false;
            }

            if (!TryReadShippingEntries(new FileSystemAssetSource(manifestPath), out var entries, cancellationToken))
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

            // The shipping loader's sky and outer-shell calls carry no is_net
            // flag. A nearby *_net GEOM therefore cannot repair a missing
            // unsuffixed authored companion (the AU/WWW corpus controls).
            var skyPath = selected.SkyName == null
                ? null
                : FindUniqueScene(
                    levelsDirectory, selected.SkyName, false, cancellationToken);
            if (selected.SkyName != null && skyPath == null)
            {
                return false;
            }

            var shellPath = selected.OuterShellName == null
                ? null
                : FindUniqueScene(
                    levelsDirectory, selected.OuterShellName, false, cancellationToken);
            if (selected.OuterShellName != null && shellPath == null)
            {
                return false;
            }

            // THUG's loose GEOM tree does not own its texture dictionaries. The
            // selected runtime scene package does: normal and network mains use
            // separate <level>scn / <level>scn_NET trees, while the sky and
            // outer shell retain their unsuffixed asset names inside that same
            // selected package. Dictionaries are optional for geometry access;
            // a missing or ambiguous exact path therefore remains null rather
            // than widening the search to another package or the MTX subtree.
            var levelTexturePath = FindUniquePackagedTexture(
                skate5Root,
                selected.LevelName,
                isNetworkVariant,
                selected.LevelName,
                isNetworkVariant,
                cancellationToken);
            var skyTexturePath = selected.SkyName == null
                ? null
                : FindUniquePackagedTexture(
                    skate5Root,
                    selected.LevelName,
                    isNetworkVariant,
                    selected.SkyName,
                    false,
                    cancellationToken);
            var shellTexturePath = selected.OuterShellName == null
                ? null
                : FindUniquePackagedTexture(
                    skate5Root,
                    selected.LevelName,
                    isNetworkVariant,
                    selected.OuterShellName,
                    false,
                    cancellationToken);

            resolved = new Resolved(
                selected,
                manifestPath,
                expectedMain,
                skyPath,
                shellPath,
                levelTexturePath,
                skyTexturePath,
                shellTexturePath,
                isNetworkVariant,
                new FileSystemAssetSource(expectedMain),
                skyPath == null ? null : new FileSystemAssetSource(skyPath),
                shellPath == null ? null : new FileSystemAssetSource(shellPath));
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
            var manifestEntry = FindUniqueArchiveEntry(
                backend.Entries, ManifestArchivePath, cancellationToken);
            if (manifestEntry == null)
            {
                return false;
            }

            if (!TryReadShippingEntries(new ArchiveAssetSource(backend, manifestEntry), out var entries, cancellationToken))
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
            var expectedMain = FindUniqueArchiveEntry(
                backend.Entries,
                ArchiveScenePath(selected.LevelName, isNetworkVariant),
                cancellationToken);
            if (expectedMain == null || !ReferenceEquals(expectedMain, source.Entry))
            {
                return false;
            }

            var sky = selected.SkyName == null
                ? null
                : FindUniqueArchiveEntry(
                    backend.Entries,
                    ArchiveScenePath(selected.SkyName, false),
                    cancellationToken);
            if (selected.SkyName != null && sky == null)
            {
                return false;
            }

            var shell = selected.OuterShellName == null
                ? null
                : FindUniqueArchiveEntry(
                    backend.Entries,
                    ArchiveScenePath(selected.OuterShellName, false),
                    cancellationToken);
            if (selected.OuterShellName != null && shell == null)
            {
                return false;
            }

            var mainSource = new ArchiveAssetSource(backend, expectedMain);
            resolved = new Resolved(
                selected,
                NormalizeArchivePath(manifestEntry.FullName),
                NormalizeArchivePath(expectedMain.FullName),
                sky == null ? null : NormalizeArchivePath(sky.FullName),
                shell == null ? null : NormalizeArchivePath(shell.FullName),
                null,
                null,
                null,
                isNetworkVariant,
                mainSource,
                sky == null ? null : new ArchiveAssetSource(backend, sky),
                shell == null ? null : new ArchiveAssetSource(backend, shell));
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

    internal static bool TryReadShippingEntries(
        AssetSource source,
        out IReadOnlyList<Entry> entries,
        CancellationToken cancellationToken)
    {
        entries = [];
        cancellationToken.ThrowIfCancellationRequested();
        using var input = source.OpenRead(cancellationToken);
        if (input.Length != ShippingManifestLength)
        {
            return false;
        }

        var prefix = new byte[28];
        input.ReadExactly(prefix);
        input.Position = ShippingManifestLength - 1;
        if (QbSectionParser.IsSectionedQb(prefix) || input.ReadByte() != (byte)QbTokenType.EndOfFile)
        {
            return false;
        }
        input.Position = 0;
        var manifest = QbFile.Parse(input, source.EntryName, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!HasExactShippingEnvelope(manifest, ShippingManifestLength)
            || !TryParse(
                manifest,
                out entries,
                out var editorAlternatives,
                cancellationToken)
            || entries.Count != 24
            || editorAlternatives.Count != 5)
        {
            entries = [];
            return false;
        }

        return true;
    }

    /// <summary>
    ///     Parses direct level definitions and the separately retained park-editor
    ///     alternatives. Duplicate level names remain in the result so only the
    ///     selected ambiguous owner is rejected by <see cref="TryResolve(AssetSource, out Resolved, CancellationToken)" />.
    /// </summary>
    internal static bool TryParse(
        QbFile qb,
        out IReadOnlyList<Entry> entries,
        out IReadOnlyList<EditorAlternative> editorAlternatives,
        CancellationToken cancellationToken = default)
    {
        entries = [];
        editorAlternatives = [];
        ArgumentNullException.ThrowIfNull(qb);
        cancellationToken.ThrowIfCancellationRequested();
        if (qb.Tokens.Count == 0
            || qb.Tokens[^1].Type != QbTokenType.EndOfFile
            || qb.Tokens.Take(qb.Tokens.Count - 1)
                .Any(static token => token.Type == QbTokenType.EndOfFile)
            || !TryValidateGenericLoader(qb))
        {
            return false;
        }

        var parsedEntries = new List<Entry>();
        var rawEditorAlternatives = new List<RawEditorAlternative>();
        EditorDefaults? editorDefaults = null;
        var structureChecksums = new HashSet<uint>();
        var tokens = qb.Tokens;

        var index = -1;
        while (++index < tokens.Count)
        {
            if ((index & 0x3FF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (tokens[index].Type == QbTokenType.KeywordScript)
            {
                if (!TryFindEndScript(tokens, index, out var scriptEnd))
                {
                    return false;
                }

                index = scriptEnd;
                continue;
            }

            if (tokens[index].Type == QbTokenType.EndOfFile)
            {
                break;
            }

            if (index + 2 >= tokens.Count
                || tokens[index].Type != QbTokenType.Name
                || tokens[index + 1].Type != QbTokenType.Equals)
            {
                if (tokens[index].Type is QbTokenType.StartStruct or QbTokenType.EndStruct
                    or QbTokenType.StartArray or QbTokenType.EndArray
                    or QbTokenType.KeywordEndScript)
                {
                    return false;
                }

                continue;
            }

            var containerStart = SkipLineTerminators(tokens, index + 2);
            if (containerStart >= tokens.Count
                || tokens[containerStart].Type is not (QbTokenType.StartStruct or QbTokenType.StartArray))
            {
                continue;
            }

            if (!TryFindContainerEnd(tokens, containerStart, out var containerEnd))
            {
                return false;
            }

            if (tokens[containerStart].Type == QbTokenType.StartArray)
            {
                index = containerEnd;
                continue;
            }

            var assignmentChecksum = tokens[index].NameChecksum;
            var kind = TryReadDefinition(
                qb,
                assignmentChecksum,
                containerStart,
                containerEnd,
                out var entry,
                out var defaults,
                out var editorAlternative);
            if (kind == DefinitionKind.Malformed)
            {
                return false;
            }

            if (kind != DefinitionKind.NotLevelDefinition
                && !structureChecksums.Add(assignmentChecksum))
            {
                return false;
            }

            switch (kind)
            {
                case DefinitionKind.DirectEntry:
                    if (entry == null || !TryValidateEntryLoader(qb, entry))
                    {
                        return false;
                    }

                    parsedEntries.Add(entry);
                    break;
                case DefinitionKind.EditorDefaults:
                    if (defaults == null || editorDefaults != null)
                    {
                        return false;
                    }

                    editorDefaults = defaults;
                    break;
                case DefinitionKind.EditorAlternative:
                    if (editorAlternative == null)
                    {
                        return false;
                    }

                    rawEditorAlternatives.Add(editorAlternative);
                    break;
            }

            index = containerEnd;
        }

        if (parsedEntries.Count == 0)
        {
            return false;
        }

        if (rawEditorAlternatives.Count > 0 && editorDefaults == null)
        {
            return false;
        }

        var parsedEditorAlternatives = new List<EditorAlternative>(rawEditorAlternatives.Count);
        if (editorDefaults != null)
        {
            foreach (var alternative in rawEditorAlternatives)
            {
                cancellationToken.ThrowIfCancellationRequested();
                parsedEditorAlternatives.Add(new EditorAlternative(
                    alternative.StructureChecksum,
                    alternative.StructureName,
                    editorDefaults.LoadScriptChecksum,
                    editorDefaults.LoadScriptName,
                    editorDefaults.LevelName,
                    alternative.SkyName,
                    alternative.OuterShellName));
            }
        }

        entries = parsedEntries;
        editorAlternatives = parsedEditorAlternatives;
        return true;
    }

    private static DefinitionKind TryReadDefinition(
        QbFile qb,
        uint assignmentChecksum,
        int start,
        int end,
        out Entry? entry,
        out EditorDefaults? defaults,
        out RawEditorAlternative? editorAlternative)
    {
        entry = null;
        defaults = null;
        editorAlternative = null;
        if (start < 0 || end >= qb.Tokens.Count
                      || qb.Tokens[start].Type != QbTokenType.StartStruct
                      || qb.Tokens[end].Type != QbTokenType.EndStruct)
        {
            return DefinitionKind.Malformed;
        }

        uint? structureChecksum = null;
        uint? loadScriptChecksum = null;
        string? level = null;
        string? sky = null;
        string? shell = null;
        string? displayName = null;
        string? loadingScreen = null;
        var inheritsEditorDefaults = false;
        var hasParkEditorMarker = false;
        var sawOwnershipMember = false;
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
                    return DefinitionKind.Malformed;
                }

                continue;
            }

            if (depth != 1 || token.Type != QbTokenType.Name)
            {
                continue;
            }

            var hasEquals = index + 1 < end
                            && qb.Tokens[index + 1].Type == QbTokenType.Equals;
            if (!hasEquals)
            {
                if (token.NameChecksum == EditorDefaultsKey)
                {
                    if (inheritsEditorDefaults)
                    {
                        return DefinitionKind.Malformed;
                    }

                    inheritsEditorDefaults = true;
                    sawOwnershipMember = true;
                }
                else if (token.NameChecksum == ParkEditorKey)
                {
                    hasParkEditorMarker = true;
                }

                continue;
            }

            if (index + 2 < end && token.NameChecksum == DisplayNameKey)
            {
                var name = qb.Tokens[index + 2];
                displayName = displayName == null && name.Type is (QbTokenType.String or QbTokenType.LocalString)
                    ? name.StringValue ?? string.Empty : string.Empty;
                continue;
            }
            if (index + 2 < end && token.NameChecksum == LoadingScreenKey)
            {
                loadingScreen = loadingScreen == null && TryReadAssetName(qb, qb.Tokens[index + 2], out var image)
                    ? image : string.Empty;
                continue;
            }

            var target = token.NameChecksum switch
            {
                var key when key == StructureNameKey => 1,
                var key when key == LoadScriptKey => 2,
                var key when key == LevelKey => 3,
                var key when key == SkyKey => 4,
                var key when key == OuterShellKey => 5,
                _ => 0
            };
            if (target == 0)
            {
                continue;
            }

            sawOwnershipMember = true;
            if (index + 2 >= end)
            {
                return DefinitionKind.Malformed;
            }

            var value = qb.Tokens[index + 2];
            switch (target)
            {
                case 1:
                    if (structureChecksum != null
                        || value.Type is not (QbTokenType.Name or QbTokenType.Enum))
                    {
                        return DefinitionKind.Malformed;
                    }

                    structureChecksum = value.NameChecksum;
                    break;
                case 2:
                    if (loadScriptChecksum != null
                        || value.Type is not (QbTokenType.Name or QbTokenType.Enum))
                    {
                        return DefinitionKind.Malformed;
                    }

                    loadScriptChecksum = value.NameChecksum;
                    break;
                case 3:
                    if (level != null || !TryReadAssetName(qb, value, out level))
                    {
                        return DefinitionKind.Malformed;
                    }

                    break;
                case 4:
                    if (sky != null || !TryReadAssetName(qb, value, out sky))
                    {
                        return DefinitionKind.Malformed;
                    }

                    break;
                case 5:
                    if (shell != null || !TryReadAssetName(qb, value, out shell))
                    {
                        return DefinitionKind.Malformed;
                    }

                    break;
            }
        }

        if (depth != 1)
        {
            return DefinitionKind.Malformed;
        }

        if (!sawOwnershipMember)
        {
            return DefinitionKind.NotLevelDefinition;
        }

        if (assignmentChecksum == EditorDefaultsKey)
        {
            if (structureChecksum != null || loadScriptChecksum == null
                                          || level == null || sky != null || shell != null
                                          || inheritsEditorDefaults || !hasParkEditorMarker)
            {
                return DefinitionKind.Malformed;
            }

            var loadScriptName = DisplayIdentifier(qb, loadScriptChecksum.Value);
            if (loadScriptName == null)
            {
                return DefinitionKind.Malformed;
            }

            defaults = new EditorDefaults(
                loadScriptChecksum.Value,
                loadScriptName,
                level);
            return DefinitionKind.EditorDefaults;
        }

        if (structureChecksum == null || structureChecksum.Value != assignmentChecksum)
        {
            return DefinitionKind.Malformed;
        }

        var structureName = DisplayIdentifier(qb, structureChecksum.Value);
        if (structureName == null)
        {
            return DefinitionKind.Malformed;
        }

        if (inheritsEditorDefaults)
        {
            if (loadScriptChecksum != null || level != null || sky == null || shell == null)
            {
                return DefinitionKind.Malformed;
            }

            editorAlternative = new RawEditorAlternative(
                structureChecksum.Value,
                structureName,
                sky,
                shell);
            return DefinitionKind.EditorAlternative;
        }

        if (loadScriptChecksum == null || level == null)
        {
            return DefinitionKind.Malformed;
        }

        var directLoadScriptName = DisplayIdentifier(qb, loadScriptChecksum.Value);
        if (directLoadScriptName == null)
        {
            return DefinitionKind.Malformed;
        }

        entry = new Entry(
            structureChecksum.Value,
            structureName,
            loadScriptChecksum.Value,
            directLoadScriptName,
            level,
            sky,
            shell)
        {
            DisplayName = string.IsNullOrWhiteSpace(displayName) || displayName.Any(char.IsControl) ? null : displayName,
            LoadingScreen = string.IsNullOrEmpty(loadingScreen) ? null : loadingScreen
        };
        return DefinitionKind.DirectEntry;
    }

    private static bool TryValidateGenericLoader(QbFile qb)
    {
        var loaders = qb.Items
            .Where(item => item.Kind == QbItemKind.Script
                           && item.NameChecksum == LoadLevelKey)
            .Take(2)
            .ToArray();
        if (loaders.Length != 1
            || !TryGetScriptRange(qb.Tokens, loaders[0], out var start, out var end)
            || !TryReadSceneCalls(
                qb.Tokens, start, end, LoadSceneKey, out var sceneCalls)
            || !TryReadSceneCalls(
                qb.Tokens, start, end, LoadCollisionKey, out var collisionCalls)
            || sceneCalls.Count != 5
            || collisionCalls.Count != 4)
        {
            return false;
        }

        var sky = FindUniqueCall(sceneCalls, SkyKey);
        var editorLevel = FindUniqueCall(sceneCalls, LevelKey, IsDictionaryKey);
        var shell = FindUniqueCall(sceneCalls, OuterShellKey, NoSuperSectorsKey);
        var networkLevel = FindUniqueCall(sceneCalls, LevelKey, IsNetKey);
        var ordinaryLevel = FindUniqueCall(sceneCalls, LevelKey);
        if (sky == null || editorLevel == null || shell == null
            || networkLevel == null || ordinaryLevel == null
            || sky.TokenIndex >= editorLevel.TokenIndex
            || editorLevel.TokenIndex >= shell.TokenIndex
            || shell.TokenIndex >= networkLevel.TokenIndex
            || networkLevel.TokenIndex >= ordinaryLevel.TokenIndex
            || !ContainsName(qb.Tokens, start, editorLevel.TokenIndex, ParkEditorKey))
        {
            return false;
        }

        var ordinaryCollision = FindCalls(collisionCalls, LevelKey);
        var networkCollision = FindCalls(collisionCalls, LevelKey, IsNetKey);
        var shellCollision = FindCalls(collisionCalls, OuterShellKey);
        return ordinaryCollision.Length == 2
               && networkCollision.Length == 1
               && shellCollision.Length == 1
               && ordinaryCollision[0].TokenIndex < networkCollision[0].TokenIndex
               && networkCollision[0].TokenIndex < ordinaryCollision[1].TokenIndex
               && ordinaryCollision[1].TokenIndex < shellCollision[0].TokenIndex;
    }

    private static bool TryReadSceneCalls(
        List<QbToken> tokens,
        int start,
        int end,
        uint callChecksum,
        out IReadOnlyList<SceneCall> calls)
    {
        var parsed = new List<SceneCall>();
        var index = start - 1;
        while (++index <= end)
        {
            if (tokens[index].Type != QbTokenType.Name
                || tokens[index].NameChecksum != callChecksum)
            {
                continue;
            }

            if (index + 4 > end
                || tokens[index + 1].Type != QbTokenType.Name
                || tokens[index + 1].NameChecksum != SceneKey
                || tokens[index + 2].Type != QbTokenType.Equals
                || tokens[index + 3].Type != QbTokenType.Arg
                || tokens[index + 4].Type != QbTokenType.Name)
            {
                calls = [];
                return false;
            }

            var lineEnd = FindLineEnd(tokens, index + 5, end);
            var flags = new HashSet<uint>();
            for (var candidate = index + 5; candidate < lineEnd; candidate++)
            {
                if (tokens[candidate].Type != QbTokenType.Name
                    || !flags.Add(tokens[candidate].NameChecksum))
                {
                    calls = [];
                    return false;
                }
            }

            parsed.Add(new SceneCall(index, tokens[index + 4].NameChecksum, flags));
            index = lineEnd;
        }

        calls = parsed;
        return true;
    }

    private static SceneCall[] FindCalls(
        IReadOnlyList<SceneCall> calls,
        uint valueChecksum,
        params uint[] exactFlags)
    {
        return calls.Where(call => call.ValueChecksum == valueChecksum
                                   && call.Flags.SetEquals(exactFlags))
            .ToArray();
    }

    private static SceneCall? FindUniqueCall(
        IReadOnlyList<SceneCall> calls,
        uint valueChecksum,
        params uint[] exactFlags)
    {
        var matches = FindCalls(calls, valueChecksum, exactFlags).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool TryValidateEntryLoader(QbFile qb, Entry entry)
    {
        var scripts = qb.Items
            .Where(item => item.Kind == QbItemKind.Script
                           && item.NameChecksum == entry.LoadScriptChecksum)
            .Take(2)
            .ToArray();
        if (scripts.Length != 1
            || !TryGetScriptRange(qb.Tokens, scripts[0], out var start, out var end))
        {
            return false;
        }

        var matches = 0;
        for (var index = start + 1; index < end; index++)
        {
            if (qb.Tokens[index].Type != QbTokenType.Name
                || qb.Tokens[index].NameChecksum != LoadLevelKey)
            {
                continue;
            }

            var lineEnd = FindLineEnd(qb.Tokens, index + 1, end);
            if (lineEnd != index + 2
                || qb.Tokens[index + 1].Type != QbTokenType.Name
                || qb.Tokens[index + 1].NameChecksum != entry.StructureChecksum)
            {
                return false;
            }

            matches++;
        }

        return matches == 1;
    }

    private static bool HasExactShippingEnvelope(QbFile qb, int byteLength)
    {
        return qb is { ScriptCount: 38, GlobalCount: 124, Tokens.Count: > 0 }
               && qb.Tokens[^1].Type == QbTokenType.EndOfFile
               && qb.Tokens[^1].Offset == byteLength - 1;
    }

    /// <summary>
    ///     Identifies THUG's canonical scene namespace without accepting an
    ///     owner. Collision selection uses this as a terminal boundary: a
    ///     damaged or ambiguous shipping root must not fall through to generic
    ///     same-stem companion guessing.
    /// </summary>
    internal static bool IsCanonicalSceneCandidate(
        AssetSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (source.FileSystemPath is { } scenePath)
            {
                if (!IsCanonicalLooseScene(Path.GetFullPath(scenePath)))
                {
                    return false;
                }

                return true;
            }

            return source is ArchiveAssetSource archive
                   && TryDescribeCanonicalArchiveScene(archive, out _, out _);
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
    ///     Reads one optional texture dictionary only from the raw scene PRE
    ///     selected by the resolved main. A missing exact entry is ordinary;
    ///     an ambiguous or malformed package throws so callers cannot fall back
    ///     to an unproven dictionary.
    /// </summary>
    internal static byte[]? ReadRawPackagedTexture(
        Resolved composition,
        string assetName,
        bool isNetworkAsset,
        out string? selectedName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(composition);
        selectedName = null;
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsOwnedTextureAsset(composition, assetName, isNetworkAsset))
        {
            throw new InvalidDataException(
                "THUG PS2 texture request is not owned by the selected level package");
        }

        var owner = composition.ManifestEntry.LevelName;
        var packageName = owner + "scn"
                                + (composition.IsNetworkVariant ? "_NET" : string.Empty)
                                + ".pre";
        var entryPath = $"levels/{assetName}/{assetName}"
                        + (isNetworkAsset ? "_net" : string.Empty)
                        + TextureSuffix;
        return ReadRawPackageEntry(
            composition,
            packageName,
            entryPath,
            out selectedName,
            cancellationToken);
    }

    /// <summary>
    ///     Reads the exact v9 collision payload path from the selected main's
    ///     raw collision PRE. Parsing and structural validation remain the
    ///     collision resolver's responsibility.
    /// </summary>
    internal static byte[]? ReadRawPackagedCollision(
        Resolved composition,
        out string? selectedName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(composition);
        var owner = composition.ManifestEntry.LevelName;
        var packageName = owner + "col"
                                + (composition.IsNetworkVariant ? "_NET" : string.Empty)
                                + ".pre";
        var entryPath = $"levels/{owner}/{owner}"
                        + (composition.IsNetworkVariant ? "_net" : string.Empty)
                        + ".col.ps2";
        return ReadRawPackageEntry(
            composition,
            packageName,
            entryPath,
            out selectedName,
            cancellationToken);
    }

    private static bool IsOwnedTextureAsset(
        Resolved composition,
        string assetName,
        bool isNetworkAsset)
    {
        if (assetName.Equals(
                composition.ManifestEntry.LevelName,
                StringComparison.OrdinalIgnoreCase))
        {
            return isNetworkAsset == composition.IsNetworkVariant;
        }

        if (isNetworkAsset)
        {
            return false;
        }

        return (composition.ManifestEntry.SkyName?.Equals(
                   assetName, StringComparison.OrdinalIgnoreCase) ?? false)
               || (composition.ManifestEntry.OuterShellName?.Equals(
                   assetName, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static byte[]? ReadRawPackageEntry(
        Resolved composition,
        string packageName,
        string entryPath,
        out string? selectedName,
        CancellationToken cancellationToken)
    {
        selectedName = null;
        cancellationToken.ThrowIfCancellationRequested();

        if (composition.LevelSource is ArchiveAssetSource archive)
        {
            var packagePath = "pre/" + packageName;
            var package = FindUniqueArchiveEntryOrThrow(
                archive.Backend.Entries,
                packagePath,
                cancellationToken);
            if (package == null)
            {
                return null;
            }

            using var nested = archive.Backend.FileSystem.TryOpenNested(package, cancellationToken);
            if (nested == null
                || nested.Type is not (ArchiveAssetType.Pre
                    or ArchiveAssetType.CompressedPre))
            {
                throw new InvalidDataException(
                    $"THUG PS2 package is not a readable PRE: {packagePath}");
            }

            var entry = FindUniqueArchiveEntryOrThrow(
                nested.Entries, entryPath, cancellationToken);
            if (entry == null)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var bytes = nested.ReadEntry(entry);
            cancellationToken.ThrowIfCancellationRequested();
            selectedName = NormalizeArchivePath(package.FullName)
                           + "::" + NormalizeArchivePath(entry.FullName);
            return bytes;
        }

        if (composition.LevelSource.FileSystemPath == null)
        {
            return null;
        }

        var manifestDirectory = Path.GetDirectoryName(
            Path.GetFullPath(composition.ManifestPath));
        var scriptsDirectory = manifestDirectory == null
            ? null
            : Path.GetDirectoryName(manifestDirectory);
        var skate5Root = scriptsDirectory == null
            ? null
            : Path.GetDirectoryName(scriptsDirectory);
        if (skate5Root == null)
        {
            throw new InvalidDataException("THUG PS2 manifest has no canonical SKATE5 root");
        }

        var preDirectory = FindUniqueChildDirectoryOrThrow(
            skate5Root, "Pre", cancellationToken);
        var packagePathOnDisk = preDirectory == null
            ? null
            : FindUniqueChildFileOrThrow(
                preDirectory, packageName, cancellationToken);
        if (packagePathOnDisk == null)
        {
            return null;
        }

        using var fileSystem = ArchiveFileSystem.TryOpen(packagePathOnDisk);
        if (fileSystem == null
            || fileSystem.Type is not (ArchiveAssetType.Pre
                or ArchiveAssetType.CompressedPre))
        {
            throw new InvalidDataException(
                $"THUG PS2 package is not a readable PRE: {packageName}");
        }

        var packagedEntry = FindUniqueArchiveEntryOrThrow(
            fileSystem.Entries, entryPath, cancellationToken);
        if (packagedEntry == null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var packagedBytes = fileSystem.ReadEntry(packagedEntry);
        cancellationToken.ThrowIfCancellationRequested();
        selectedName = Path.GetFileName(packagePathOnDisk)
                       + "::" + NormalizeArchivePath(packagedEntry.FullName);
        return packagedBytes;
    }

    private static bool TryGetScriptRange(
        List<QbToken> tokens,
        QbItem item,
        out int start,
        out int end)
    {
        start = item.StartTokenIndex;
        end = -1;
        return start >= 0 && start < tokens.Count
                          && tokens[start].Type == QbTokenType.KeywordScript
                          && TryFindEndScript(tokens, start, out end);
    }

    private static bool TryFindEndScript(
        List<QbToken> tokens,
        int start,
        out int end)
    {
        end = -1;
        for (var index = start + 1; index < tokens.Count; index++)
        {
            if (tokens[index].Type == QbTokenType.KeywordScript)
            {
                return false;
            }

            if (tokens[index].Type == QbTokenType.KeywordEndScript)
            {
                end = index;
                return true;
            }

            if (tokens[index].Type == QbTokenType.EndOfFile)
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryFindContainerEnd(
        List<QbToken> tokens,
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

    private static int SkipLineTerminators(List<QbToken> tokens, int index)
    {
        while (index < tokens.Count
               && tokens[index].Type is QbTokenType.EndOfLine
                   or QbTokenType.EndOfLineNumber)
        {
            index++;
        }

        return index;
    }

    private static int FindLineEnd(List<QbToken> tokens, int start, int limit)
    {
        for (var index = start; index <= limit; index++)
        {
            if (tokens[index].Type is QbTokenType.EndOfLine
                or QbTokenType.EndOfLineNumber
                or QbTokenType.KeywordEndScript
                or QbTokenType.EndOfFile)
            {
                return index;
            }
        }

        return limit;
    }

    private static bool ContainsName(
        List<QbToken> tokens,
        int start,
        int end,
        uint checksum)
    {
        for (var index = start; index < end; index++)
        {
            if (tokens[index].Type == QbTokenType.Name
                && tokens[index].NameChecksum == checksum)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadAssetName(QbFile qb, QbToken token, out string? value)
    {
        value = token.Type switch
        {
            QbTokenType.String or QbTokenType.LocalString => token.StringValue,
            QbTokenType.Name or QbTokenType.Enum => qb.ResolveName(token.NameChecksum),
            _ => null
        };
        return value != null && IsIdentifier(value);
    }

    private static string? DisplayIdentifier(QbFile qb, uint checksum)
    {
        var value = qb.ResolveName(checksum);
        return IsIdentifier(value) ? value : null;
    }

    private static bool IsCanonicalLooseScene(string fullScenePath)
    {
        if (!TryStripSceneSuffix(
                Path.GetFileName(fullScenePath), out var levelStem, out _))
        {
            return false;
        }

        var ownerDirectory = Path.GetDirectoryName(fullScenePath);
        var candidateLevels = ownerDirectory == null
            ? null
            : Path.GetDirectoryName(ownerDirectory);
        var candidateRoot = candidateLevels == null
            ? null
            : Path.GetDirectoryName(candidateLevels);
        var buildRoot = candidateRoot == null
            ? null
            : Path.GetDirectoryName(candidateRoot);
        if (ownerDirectory == null || candidateLevels == null || candidateRoot == null
            || buildRoot == null
            || !Path.GetFileName(ownerDirectory).Equals(
                levelStem, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(candidateLevels).Equals(
                "Levels", StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(candidateRoot).Equals(
                "SKATE5", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(buildRoot).Equals(
                "MTX", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    private static bool TryDescribeCanonicalArchiveScene(
        ArchiveAssetSource source,
        out string levelStem,
        out bool isNetworkVariant)
    {
        levelStem = string.Empty;
        isNetworkVariant = false;
        if (!ThugPs2ParkCatalog.IsArchiveCandidate(source.Backend))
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

    internal static string ArchiveScenePath(string assetName, bool isNetworkVariant)
    {
        return $"levels/{assetName}/{assetName}"
               + (isNetworkVariant ? "_net" : string.Empty)
               + SceneSuffix;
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

    private static ArchiveEntry? FindUniqueArchiveEntryOrThrow(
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
                throw new InvalidDataException(
                    $"Ambiguous THUG PS2 package entry: {normalizedExpected}");
            }

            match = entry;
        }

        return match;
    }

    private static string NormalizeArchivePath(string value)
    {
        return value.Replace('\\', '/').Trim('/');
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

    private static string? FindUniquePackagedTexture(
        string skate5Root,
        string packageOwner,
        bool isNetworkPackage,
        string assetName,
        bool isNetworkTexture,
        CancellationToken cancellationToken)
    {
        try
        {
            var preDirectory = FindUniqueChildDirectory(
                skate5Root, "Pre", cancellationToken);
            if (preDirectory == null)
            {
                return null;
            }

            var packageName = packageOwner
                              + "scn"
                              + (isNetworkPackage ? "_NET" : string.Empty);
            var packageDirectory = FindUniqueChildDirectory(
                preDirectory, packageName, cancellationToken);
            var levelsDirectory = packageDirectory == null
                ? null
                : FindUniqueChildDirectory(packageDirectory, "Levels", cancellationToken);
            var assetDirectory = levelsDirectory == null
                ? null
                : FindUniqueChildDirectory(levelsDirectory, assetName, cancellationToken);
            var fileName = assetName
                           + (isNetworkTexture ? "_net" : string.Empty)
                           + TextureSuffix;
            return assetDirectory == null
                ? null
                : FindUniqueChildFile(assetDirectory, fileName, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException)
        {
            // Texture dictionaries are optional. Incomplete or inaccessible
            // extracted PRE state must not revoke already-proven scene ownership.
            return null;
        }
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

    private static string? FindUniqueChildDirectoryOrThrow(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        return SelectUniqueOwnedPathOrThrow(
            Directory.EnumerateDirectories(directory), name, cancellationToken);
    }

    private static string? FindUniqueChildFileOrThrow(
        string directory,
        string name,
        CancellationToken cancellationToken)
    {
        return SelectUniqueOwnedPathOrThrow(
            Directory.EnumerateFiles(directory), name, cancellationToken);
    }

    private static string? SelectUniqueOwnedPathOrThrow(
        IEnumerable<string> candidates,
        string name,
        CancellationToken cancellationToken)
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
                throw new InvalidDataException(
                    $"Ambiguous THUG PS2 package path: {name}");
            }

            match = candidate;
        }

        return match;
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

    internal sealed record Entry(
        uint StructureChecksum,
        string StructureName,
        uint LoadScriptChecksum,
        string LoadScriptName,
        string LevelName,
        string? SkyName,
        string? OuterShellName)
    {
        internal string? DisplayName { get; init; }
        internal string? LoadingScreen { get; init; }
    }

    /// <summary>
    ///     One runtime-selected park-editor theme. All five shipping alternatives
    ///     inherit the same <c>sk5ed</c> main, so a selected GEOM path alone cannot
    ///     choose one and these records are diagnostic rather than auto-resolvable.
    /// </summary>
    internal sealed record EditorAlternative(
        uint StructureChecksum,
        string StructureName,
        uint LoadScriptChecksum,
        string LoadScriptName,
        string LevelName,
        string SkyName,
        string OuterShellName);

    internal sealed record Resolved(
        Entry ManifestEntry,
        string ManifestPath,
        string LevelScenePath,
        string? SkyScenePath,
        string? OuterShellScenePath,
        string? LevelTexturePath,
        string? SkyTexturePath,
        string? OuterShellTexturePath,
        bool IsNetworkVariant,
        AssetSource LevelSource,
        AssetSource? SkySource,
        AssetSource? OuterShellSource);

    private sealed record EditorDefaults(
        uint LoadScriptChecksum,
        string LoadScriptName,
        string LevelName);

    private sealed record RawEditorAlternative(
        uint StructureChecksum,
        string StructureName,
        string SkyName,
        string OuterShellName);

    private sealed record SceneCall(int TokenIndex, uint ValueChecksum, IReadOnlySet<uint> Flags);

    private enum DefinitionKind
    {
        NotLevelDefinition,
        DirectEntry,
        EditorDefaults,
        EditorAlternative,
        Malformed
    }
}
