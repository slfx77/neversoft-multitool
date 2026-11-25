using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

internal static partial class Thps4Ps2LevelManifest
{
    // These bytecode profiles include the control flow, not just the presence
    // of LoadPipPre/LoadCollision tokens. In the final PS2 Levels.qb, load_level
    // loads ARG colpre then ARG level, and park_editor separately loads
    // outer_shell + "col.pre" then ARG outer_shell. The editor render main is
    // is_dictionary; Load_Sk4Ed's IsPs2 branch selects the two authored themes.
    // Unknown/edited loader logic declines this optional composition. The
    // independent render-only manifest reader deliberately remains unchanged.
    private const string CollisionLoaderSha256 =
        "506570C07ED7B2140B4E8D709DF7F9D86F6D15529BD287873FBEC523039B7697";

    private const string EditorLoaderSha256 =
        "32F8400726338388B29080C608E27AF678A5754D72D3001A228032BBF2AB5912";

    /// <summary>
    ///     The entire loose or archived SKATE4/Levels namespace is terminal, including
    ///     selected skies/shells and damaged owner names. They must not inherit
    ///     a loose same-stem COL after the authored PRE relation is rejected.
    /// </summary>
    internal static bool IsCanonicalSceneCandidate(
        AssetSource source,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Reserve the authored WAD namespace even when its manifest or PRE is
        // missing, so archive-wide/same-stem lookup cannot bypass the proof.
        if (source is ArchiveAssetSource archive
            && Path.GetFileName(archive.Backend.ArchivePath)
                .Equals("SKATE4.WAD", StringComparison.OrdinalIgnoreCase))
        {
            var entryPath = archive.Entry.FullName.Replace('\\', '/').TrimStart('/');
            return entryPath.StartsWith("Levels/", StringComparison.OrdinalIgnoreCase)
                   || entryPath.StartsWith("SKATE4/Levels/", StringComparison.OrdinalIgnoreCase);
        }

        if (source.FileSystemPath is not { } path)
        {
            return false;
        }

        try
        {
            for (var directory = Directory.GetParent(Path.GetFullPath(path));
                 directory?.Parent != null;
                 directory = directory.Parent)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (directory.Name.Equals("Levels", StringComparison.OrdinalIgnoreCase)
                    && directory.Parent.Name.Equals("SKATE4", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            return false;
        }

        return false;
    }

    internal static bool TryResolveCollision(
        string scenePath,
        out CollisionResolved? resolved,
        CancellationToken cancellationToken = default)
    {
        resolved = null;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!TryResolve(scenePath, out var composition, cancellationToken)
                || composition == null)
            {
                return false;
            }

            var bytes = File.ReadAllBytes(composition.ManifestPath);
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadCollisionOwner(bytes, composition.ManifestEntry,
                    out var packageName, cancellationToken))
            {
                return false;
            }

            var skate4Root = Path.GetDirectoryName(Path.GetDirectoryName(composition.ManifestPath)!)!;
            var preDirectory = FindUniqueChildDirectory(skate4Root, "pre", cancellationToken);
            if (preDirectory == null)
            {
                return false;
            }

            var mainPackage = FindUniqueChildFile(preDirectory, packageName!, cancellationToken);
            var shellPackage = composition.ManifestEntry.OuterShellName == null
                ? null
                : FindUniqueChildFile(preDirectory, composition.ManifestEntry.OuterShellName + "col.pre", cancellationToken);
            if (mainPackage == null || (composition.ManifestEntry.OuterShellName != null && shellPackage == null))
            {
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            resolved = new CollisionResolved(composition, mainPackage, shellPackage);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or InvalidDataException or ArgumentException
                                       or NotSupportedException or OverflowException
                                       or IndexOutOfRangeException or KeyNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Validates the complete original loader and owner table, then returns
    ///     the selected render composition's literal collision PRE filename.
    ///     Loose and WAD callers apply the same proof to their own manifest bytes.
    /// </summary>
    internal static bool TryReadCollisionOwner(
        byte[] bytes, Entry expected, out string? packageName, CancellationToken cancellationToken)
    {
        packageName = null;
        cancellationToken.ThrowIfCancellationRequested();
        var qb = QbFile.Parse(bytes);
        if (!HasExactCollisionManifestEnvelope(bytes, qb, cancellationToken)
            || !TryParseCollisionOwners(bytes, qb, out var owners, cancellationToken)
            || !owners.TryGetValue(expected.LevelName, out var owner)
            || owner.Entry != expected)
        {
            return false;
        }

        packageName = owner.PackageName;
        return true;
    }

    private static bool TryParseCollisionOwners(
        ReadOnlySpan<byte> bytes,
        QbFile qb,
        out Dictionary<string, CollisionOwner> owners,
        CancellationToken cancellationToken)
    {
        owners = new Dictionary<string, CollisionOwner>(StringComparer.OrdinalIgnoreCase);
        // This collision profile is the complete final build's thirteen-owner
        // table. A removed/malformed owner must not disappear from both readers
        // and accidentally validate the remaining twelve as a complete profile.
        if (!TryParse(qb, out var renderEntries) || renderEntries.Count != 13)
        {
            return false;
        }

        var tokens = qb.Tokens;
        var scripts = new Dictionary<uint, (int Start, int End)>();
        var definitions = new Dictionary<uint, (int Start, int End)>();
        var symbols = new HashSet<uint>();
        var index = -1;
        while (++index < tokens.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tokens[index].Type == QbTokenType.Name)
            {
                // The runtime skips both EOL forms between a global name and
                // '='. Such an assignment can replace an otherwise valid owner.
                var equalsIndex = index + 1;
                while (equalsIndex < tokens.Count && tokens[equalsIndex].Type is
                           QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    equalsIndex++;
                }

                if (equalsIndex < tokens.Count && tokens[equalsIndex].Type == QbTokenType.Equals
                                               && !symbols.Add(tokens[index].NameChecksum))
                {
                    return false;
                }
            }

            if (tokens[index].Type == QbTokenType.KeywordScript)
            {
                var start = index;
                if (++index >= tokens.Count || tokens[index].Type != QbTokenType.Name)
                {
                    return false;
                }

                var key = tokens[index].NameChecksum;
                if (!symbols.Add(key))
                {
                    return false;
                }

                while (++index < tokens.Count && tokens[index].Type != QbTokenType.KeywordEndScript)
                {
                    if (tokens[index].Type is QbTokenType.KeywordScript or QbTokenType.EndOfFile)
                    {
                        return false;
                    }
                }

                if (index >= tokens.Count || !scripts.TryAdd(key, (start, index)))
                {
                    return false;
                }
            }
            else if (tokens[index].Type == QbTokenType.Name
                     && index + 2 < tokens.Count
                     && tokens[index + 1].Type == QbTokenType.Equals
                     && tokens[index + 2].Type is QbTokenType.StartStruct or QbTokenType.StartArray)
            {
                var key = tokens[index].NameChecksum;
                var start = index + 2;
                var stack = new Stack<QbTokenType>();
                index = start;
                do
                {
                    var type = tokens[index].Type;
                    if (type is QbTokenType.StartStruct or QbTokenType.StartArray)
                    {
                        stack.Push(type == QbTokenType.StartStruct ? QbTokenType.EndStruct : QbTokenType.EndArray);
                    }
                    else if (type is QbTokenType.EndStruct or QbTokenType.EndArray)
                    {
                        if (stack.Count == 0 || stack.Pop() != type)
                        {
                            return false;
                        }
                    }
                    else if (type is QbTokenType.KeywordScript or QbTokenType.KeywordEndScript or QbTokenType.EndOfFile)
                    {
                        return false;
                    }

                    if (stack.Count == 0)
                    {
                        break;
                    }
                } while (++index < tokens.Count);

                if (stack.Count != 0 || !definitions.TryAdd(key, (start, index)))
                {
                    return false;
                }
            }
            else if (tokens[index].Type is QbTokenType.StartStruct or QbTokenType.EndStruct
                     or QbTokenType.StartArray or QbTokenType.EndArray or QbTokenType.KeywordEndScript)
            {
                return false;
            }
        }

        if (!scripts.TryGetValue(Key("load_level"), out var genericLoader)
            || !HasScriptFingerprint(bytes, tokens, genericLoader, CollisionLoaderSha256))
        {
            return false;
        }

        // Validate every literal ownership definition, including ones that the
        // permissive render-only parser would skip on malformed optional fields.
        var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ownerSymbols = renderEntries.Values.Select(static entry => Key(entry.StructureName)).ToHashSet();
        foreach (var (structure, range) in definitions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ownerSymbols.Contains(structure))
            {
                if (qb.ResolveName(structure).StartsWith("Level_", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                continue;
            }

            if (tokens[range.Start].Type != QbTokenType.StartStruct)
            {
                return false;
            }

            var fields = new Dictionary<uint, QbToken>();
            var parkEditor = false;
            var fieldIndex = range.Start;
            while (++fieldIndex < range.End)
            {
                var token = tokens[fieldIndex];
                if (token.Type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber)
                {
                    continue;
                }
                // The proven thirteen definitions are flat literal scalar
                // components. Bare names / unnamed structs can merge globals
                // into this same QB structure at runtime, so skipping nested
                // containers or expressions would permit hidden overrides.
                if (token.Type != QbTokenType.Name)
                {
                    return false;
                }

                if (token.NameChecksum == Key("park_editor"))
                {
                    if (parkEditor || (fieldIndex + 1 < range.End && tokens[fieldIndex + 1].Type == QbTokenType.Equals))
                    {
                        return false;
                    }

                    parkEditor = true;
                    continue;
                }

                if (fieldIndex + 2 >= range.End || tokens[fieldIndex + 1].Type != QbTokenType.Equals
                                           || tokens[fieldIndex + 2].Type is not (QbTokenType.Name or QbTokenType.Enum
                                               or QbTokenType.Integer or QbTokenType.HexInteger or QbTokenType.Float
                                               or QbTokenType.String or QbTokenType.LocalString or QbTokenType.Vector
                                               or QbTokenType.Pair)
                                           || !fields.TryAdd(token.NameChecksum, tokens[fieldIndex + 2]))
                {
                    return false;
                }

                fieldIndex += 2;
            }

            if (!fields.ContainsKey(Key("level")) && !fields.ContainsKey(Key("colpre")))
            {
                continue;
            }

            if (!fields.TryGetValue(Key("level"), out var levelToken)
                || !TryReadCollisionAssetName(qb, levelToken, out var level)
                || !renderEntries.TryGetValue(level, out var entry)
                || Key(entry.StructureName) != structure
                || !fields.TryGetValue(Key("structure_name"), out var structureToken)
                || structureToken.Type != QbTokenType.Name || structureToken.NameChecksum != structure
                || !fields.TryGetValue(Key("load_script"), out var loaderToken)
                || loaderToken.Type != QbTokenType.Name
                || !scripts.TryGetValue(loaderToken.NameChecksum, out var loader)
                || !fields.TryGetValue(Key("colpre"), out var packageToken)
                || packageToken.Type != QbTokenType.String
                || packageToken.StringValue is not { } package
                || !IsCollisionPackageName(package)
                || !packages.Add(package)
                || !MatchesOptionalAsset(qb, fields, "sky", entry.SkyName)
                || !MatchesOptionalAsset(qb, fields, "outer_shell", entry.OuterShellName)
                || parkEditor != (entry.OuterShellName != null))
            {
                return false;
            }

            if (parkEditor)
            {
                if (loaderToken.NameChecksum != Key("Load_Sk4Ed")
                    || !((structure == Key("Level_Sk4Ed") && level.Equals("sk4ed", StringComparison.OrdinalIgnoreCase))
                         || (structure == Key("Level_Sk4Ed2") &&
                             level.Equals("sk4ed2", StringComparison.OrdinalIgnoreCase)))
                    || !entry.OuterShellName!.Equals(level + "_shell", StringComparison.OrdinalIgnoreCase)
                    || !HasScriptFingerprint(bytes, tokens, loader, EditorLoaderSha256))
                {
                    return false;
                }
            }
            else if (!HasOrdinaryCollisionLoader(tokens, loader, structure))
            {
                return false;
            }

            if (!owners.TryAdd(level, new CollisionOwner(entry, package)))
            {
                return false;
            }
        }

        return owners.Count > 0 && owners.Count == renderEntries.Count;
    }

    private static bool HasOrdinaryCollisionLoader(
        List<QbToken> tokens, (int Start, int End) range, uint structure)
    {
        if (range.Start + 2 >= range.End
            || tokens[range.Start + 2].Type is not (QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber))
        {
            return false;
        }

        var statements = new List<List<QbToken>>();
        var statement = new List<QbToken>();
        for (var index = range.Start + 3; index < range.End; index++)
        {
            var token = tokens[index];
            if (token.Type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber)
            {
                if (statement.Count != 0)
                {
                    statements.Add(statement);
                    statement = [];
                }
            }
            else
            {
                statement.Add(token);
            }
        }

        if (statement.Count != 0 || statements.Count is not (1 or 2)
                                 || statements[0].Count != 2
                                 || !IsName(statements[0][0], "load_level") || statements[0][1].Type != QbTokenType.Name
                                 || statements[0][1].NameChecksum != structure)
        {
            return false;
        }
        // School's sole extra statement unlocks its menu flag. No condition or
        // parameter override may change the selected collision scene.
        return statements.Count == 1
               || (structure == Key("level_Sch") && statements[1].Count == 4
                                                 && IsName(statements[1][0], "SetGlobalFlag")
                                                 && IsName(statements[1][1], "flag") &&
                                                 statements[1][2].Type == QbTokenType.Equals
                                                 && IsName(statements[1][3], "LEVEL_UNLOCKED_SCH"));
    }

    private static bool HasScriptFingerprint(ReadOnlySpan<byte> bytes,
        List<QbToken> tokens, (int Start, int End) range, string expected)
    {
        var start = checked((int)tokens[range.Start].Offset);
        var end = checked((int)tokens[range.End].Offset + 1);
        return Convert.ToHexString(SHA256.HashData(bytes[start..end])) == expected;
    }

    private static bool MatchesOptionalAsset(QbFile qb, Dictionary<uint, QbToken> fields,
        string field, string? expected)
    {
        return fields.TryGetValue(Key(field), out var token)
            ? expected != null && TryReadCollisionAssetName(qb, token, out var value)
                               && value.Equals(expected, StringComparison.Ordinal)
            : expected == null;
    }

    private static bool TryReadCollisionAssetName(QbFile qb, QbToken token, out string value)
    {
        value = token.Type switch
        {
            QbTokenType.String or QbTokenType.LocalString => token.StringValue ?? string.Empty,
            QbTokenType.Name or QbTokenType.Enum => qb.ResolveName(token.NameChecksum),
            _ => string.Empty
        };
        return IsIdentifier(value);
    }

    private static bool IsCollisionPackageName(string name)
    {
        return name.EndsWith(".pre", StringComparison.OrdinalIgnoreCase)
               && IsIdentifier(name[..^4]);
    }

    private static uint Key(string name)
    {
        return QbChecksum.HashLower(name);
    }

    private static bool IsName(QbToken token, string name)
    {
        return token.Type == QbTokenType.Name && token.NameChecksum == Key(name);
    }

    // QbFile is a diagnostic reader with deliberate recovery. Collision
    // ownership instead requires one contiguous classic token stream, exact
    // terminal EOF, and non-conflicting valid local checksum names.
    private static bool HasExactCollisionManifestEnvelope(
        byte[] data, QbFile qb, CancellationToken cancellationToken)
    {
        ReadOnlySpan<byte> bytes = data;
        if (bytes.IsEmpty || QbSectionParser.IsSectionedQb(data)
                          || qb.Tokens.Count == 0 || qb.Tokens[^1].Type != QbTokenType.EndOfFile)
        {
            return false;
        }

        var cursor = 0;
        var names = new Dictionary<uint, string>();
        foreach (var token in qb.Tokens)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cursor >= bytes.Length || token.Offset != cursor || bytes[cursor++] != (byte)token.Type)
            {
                return false;
            }

            if (token.Type == QbTokenType.EndOfFile)
            {
                return cursor == bytes.Length;
            }

            var size = 0;
            switch (token.Type)
            {
                case QbTokenType.EndOfLineNumber:
                case QbTokenType.Name:
                case QbTokenType.Integer:
                case QbTokenType.HexInteger:
                case QbTokenType.Enum:
                case QbTokenType.Float:
                case QbTokenType.Jump:
                case QbTokenType.RuntimeCFunction:
                case QbTokenType.RuntimeMemberFunction:
                    size = 4;
                    break;
                case QbTokenType.Vector: size = 12; break;
                case QbTokenType.Pair: size = 8; break;
                case QbTokenType.String:
                case QbTokenType.LocalString:
                    if (bytes.Length - cursor < 4)
                    {
                        return false;
                    }

                    var length = BinaryPrimitives.ReadInt32LittleEndian(bytes[cursor..]);
                    if (length <= 0 || length > bytes.Length - cursor - 4
                                    || bytes[cursor + 4 + length - 1] != 0
                                    || bytes.Slice(cursor + 4, length - 1).Contains((byte)0))
                    {
                        return false;
                    }

                    size = checked(4 + length);
                    break;
                case QbTokenType.ChecksumName:
                    if (bytes.Length - cursor < 5)
                    {
                        return false;
                    }

                    var nameLength = bytes[(cursor + 4)..].IndexOf((byte)0);
                    if (nameLength <= 0)
                    {
                        return false;
                    }

                    var checksum = BinaryPrimitives.ReadUInt32LittleEndian(bytes[cursor..]);
                    var name = Encoding.ASCII.GetString(bytes.Slice(cursor + 4, nameLength));
                    if (QbChecksum.HashLower(name) != checksum
                        || (names.TryGetValue(checksum, out var previous) && previous != name))
                    {
                        return false;
                    }

                    names[checksum] = name;
                    size = checked(5 + nameLength);
                    break;
                case QbTokenType.KeywordRandom:
                case QbTokenType.KeywordRandom2:
                case QbTokenType.KeywordRandomNoRepeat:
                case QbTokenType.KeywordRandomPermute:
                    if (bytes.Length - cursor < 4)
                    {
                        return false;
                    }

                    var count = BinaryPrimitives.ReadInt32LittleEndian(bytes[cursor..]);
                    if (count <= 0 || count > (bytes.Length - cursor - 4) / 6)
                    {
                        return false;
                    }

                    size = checked(4 + count * 6);
                    break;
                default:
                    if ((byte)token.Type > 68)
                    {
                        return false;
                    }

                    break;
            }

            if (size > bytes.Length - cursor)
            {
                return false;
            }

            cursor += size;
        }

        return false;
    }

    internal sealed record CollisionResolved(
        Resolved Composition,
        string MainPackagePath,
        string? OuterShellPackagePath);

    private sealed record CollisionOwner(Entry Entry, string PackageName);
}
