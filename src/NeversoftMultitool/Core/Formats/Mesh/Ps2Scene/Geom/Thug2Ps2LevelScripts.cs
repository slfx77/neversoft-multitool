// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using Entry = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Thug2Ps2LevelManifest.Entry;
using MenuEntry = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Thug2Ps2LevelManifest.MenuEntry;
using MenuEntryKind = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Thug2Ps2LevelManifest.MenuEntryKind;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Matches shipping level-select loaders to their original level definitions and PRE ownership fields.</summary>
internal static class Thug2Ps2LevelScripts
{
    private static readonly uint LevelSelectMenuKey =
        QbChecksum.HashLower("level_select_menu_level_info");

    private static readonly uint LevelKey = QbChecksum.HashLower("level");
    private static readonly uint DevkitOnlyKey = QbChecksum.HashLower("DEVKIT_ONLY");
    private static readonly uint ScenePreKey = QbChecksum.HashLower("scnpre");
    private static readonly uint CollisionPreKey = QbChecksum.HashLower("colpre");

    private static readonly Dictionary<uint, (string Name, MenuEntryKind Kind, string? Level)>
        ExpectedMenuEntries = BuildExpectedMenuEntries();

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
        foreach (var loadScriptChecksum in menuEntries.Where(static entry =>
                     entry.Kind == MenuEntryKind.Shipping).Select(static entry => entry.LoadScriptChecksum))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = levelDefinitions
                .Where(definition => definition.LoadScriptChecksum
                                     == loadScriptChecksum)
                .Take(2)
                .ToArray();
            if (matches.Length != 1
                || !ExpectedMenuEntries.TryGetValue(
                    loadScriptChecksum, out var expected)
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

            selected.Add(new Entry(definition, definition.SkyName, scenePre, collisionPre));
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

    internal static bool HasSingleTerminalEof(QbFile qb)
    {
        return qb.Tokens.Count > 0
               && qb.Tokens[^1].Type == QbTokenType.EndOfFile
               && qb.Tokens.Take(qb.Tokens.Count - 1)
                   .All(static token => token.Type != QbTokenType.EndOfFile);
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

    private static Dictionary<uint, (string Name, MenuEntryKind Kind, string? Level)>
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
}
