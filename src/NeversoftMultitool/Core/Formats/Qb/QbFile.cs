using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>
///     Parsed representation of a QB file. Contains the raw token stream
///     plus pre-indexed top-level items (scripts and global definitions).
///     Format reference: THUG source Gel/Scripting/tokens.h, skiptoken.cpp, parse.cpp.
///     THAW-generation sectioned QB files (see <see cref="QbSectionParser" />) are
///     detected by signature and parsed into an equivalent token stream, so both
///     generations flow through the same indexing and decompilation.
/// </summary>
public sealed class QbFile
{
    public string FileName { get; init; } = "";
    public List<QbToken> Tokens { get; init; } = [];
    internal QbDialect Dialect { get; init; }

    /// <summary>
    ///     Checksum-to-name mappings defined within this file (from CHECKSUM_NAME tokens).
    /// </summary>
    public Dictionary<uint, string> LocalNames { get; init; } = new();

    /// <summary>
    ///     Pre-indexed top-level items: scripts and global definitions.
    /// </summary>
    public List<QbItem> Items { get; init; } = [];

    public int ScriptCount => Items.Count(i => i.Kind == QbItemKind.Script);
    public int GlobalCount => Items.Count(i => i.Kind == QbItemKind.Global);

    /// <summary>
    ///     Resolve a checksum to a name using local names first, then global QbKey dictionary.
    /// </summary>
    public string ResolveName(uint checksum)
    {
        if (LocalNames.TryGetValue(checksum, out var local))
        {
            return local;
        }

        var global = QbKey.QbKey.TryResolve(checksum);
        if (global != null)
        {
            return global;
        }

        return $"#\"0x{checksum:X8}\"";
    }

    /// <summary>
    ///     Parse a QB file from disk.
    /// </summary>
    public static QbFile Parse(string path)
    {
        var data = File.ReadAllBytes(path);
        return Parse(data, Path.GetFileName(path), QbDialectResolver.ForFile(path));
    }

    /// <summary>
    ///     Parse a QB file from a byte array.
    /// </summary>
    public static QbFile Parse(byte[] data, string fileName = "")
        => Parse(data, fileName, QbDialect.Standard);

    internal static QbFile Parse(byte[] data, string fileName, QbDialect dialect, bool sectionedWideStrings = false)
    {
        if (QbSectionParser.IsSectionedQb(data))
            return FromTokens(QbSectionParser.ParseToTokens(new BorrowedBinaryReader(data), fileName, sectionedWideStrings), fileName);
        dialect = QbDialectResolver.ForClassicContent(dialect, fileName, data);
        var input = new QbTokenInput(data);
        return ParseClassic(ref input, fileName, dialect);
    }

    /// <summary>Parses a borrowed seekable QB cursor without retaining a complete encoded-input copy.</summary>
    /// <param name="stream">A readable, seekable cursor positioned at the first encoded byte; never disposed here.</param>
    /// <param name="fileName">The unchanged script identity supplied to the returned document.</param>
    /// <param name="cancellationToken">Cancels encoded reads, sectioned values and classic token parsing.</param>
    /// <returns>The existing tokens, name mappings, and top-level index.</returns>
    /// <remarks>
    /// Classic QB uses a 64 KiB encoded-input window. Sectioned QB first validates its complete captured
    /// extent through bounded reads, then uses the same value parser over borrowed ranges. Parsed tokens,
    /// strings, script bodies and item storage still scale with recognized content. Offsets are relative to
    /// the captured incoming position; sectioned parsing finishes at that extent's end. The caller retains
    /// the cursor and its source owner through this synchronous parse and any input failures.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The cursor is null.</exception>
    /// <exception cref="ArgumentException">The cursor cannot read or seek, or its position is outside its extent.</exception>
    /// <exception cref="NotSupportedException">The remaining encoded input exceeds the original int.MaxValue envelope.</exception>
    /// <exception cref="OperationCanceledException">Cancellation is observed before or during parsing.</exception>
    /// <exception cref="EndOfStreamException">The cursor ends before its captured extent.</exception>
    public static QbFile Parse(Stream stream, string fileName = "", CancellationToken cancellationToken = default)
        => Parse(stream, fileName, cancellationToken, QbDialect.Standard);

    internal static QbFile Parse(Stream stream, string fileName, CancellationToken cancellationToken, QbDialect dialect,
        bool sectionedWideStrings = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        var reader = new BorrowedBinaryReader(stream, cancellationToken);
        var capturedEnd = checked(stream.Position + reader.Length);
        if (reader.Length > int.MaxValue)
        {
            throw new NotSupportedException("QB input exceeds the supported encoded-input extent.");
        }

        if (reader.Length >= 7)
        {
            Span<byte> prefix = stackalloc byte[(int)Math.Min(28, reader.Length)];
            reader.Read(0, prefix);
            if (prefix.Length == 28 && QbSectionParser.IsSectionedQb(prefix.ToArray()))
            {
                return ParseSectionedInput(stream, reader, capturedEnd, fileName, sectionedWideStrings);
            }
            dialect = QbDialectResolver.ForClassicContent(dialect, fileName, prefix);
        }

        var input = new QbTokenInput(reader);
        try
        {
            return ParseClassic(ref input, fileName, dialect, stream);
        }
        finally
        {
            input.Dispose();
        }
    }

    /// <summary>Tries fast menu branches when an ordinary parse leaves an authored script open.</summary>
    private static QbFile ParseClassic(ref QbTokenInput input, string fileName, QbDialect dialect, Stream? stream = null)
    {
        var tokens = QbTokenizer.Tokenize(ref input, false, null, dialect);
        input.CancellationToken.ThrowIfCancellationRequested();
        // Underground also uses these names. Keep a complete ordinary parse, even when its header matches THUG2.
        if (dialect == QbDialect.Standard && QbDialectResolver.IsMenuBuilder(fileName) &&
            tokens.Count(static token => token.Type == QbTokenType.KeywordScript) >
            tokens.Count(static token => token.Type == QbTokenType.KeywordEndScript))
        {
            var position = stream?.Position;
            var menu = QbTokenizer.Tokenize(ref input, false, null, QbDialect.Thug2Menu);
            var starts = menu.Count(static token => token.Type == QbTokenType.KeywordScript);
            if (menu.Count > 0 && menu[^1].Type == QbTokenType.EndOfFile &&
                menu[^1].Offset == input.Length - 1 && starts > 0 &&
                starts == menu.Count(static token => token.Type == QbTokenType.KeywordEndScript))
            {
                tokens = menu;
                dialect = QbDialect.Thug2Menu;
            }
            else if (stream is not null && position is long previousPosition)
            {
                stream.Position = previousPosition;
            }
        }

        input.CancellationToken.ThrowIfCancellationRequested();
        var parsed = FromTokens(tokens, fileName, dialect);
        input.CancellationToken.ThrowIfCancellationRequested();
        return parsed;
    }

    /// <summary>Retains complete-source read admission while parsing sectioned values from bounded borrowed ranges.</summary>
    /// <param name="stream">The original caller-owned cursor; its lifetime is never released here.</param>
    /// <param name="reader">The captured remaining extent and original cancellation token.</param>
    /// <param name="capturedEnd">The absolute end position retained by the former complete encoded read.</param>
    /// <param name="fileName">The unchanged source identity in the returned document.</param>
    /// <param name="sectionedWideStrings">A source-qualified owner requires UTF-16BE StringW values.</param>
    /// <returns>The same synthesized tokens, names and top-level items.</returns>
    /// <exception cref="EndOfStreamException">Any byte of the captured extent is unavailable, including ignored trailing bytes.</exception>
    /// <exception cref="InvalidDataException">The original sectioned header, pointers or values are invalid.</exception>
    /// <exception cref="OperationCanceledException">The original token cancels validation, value reads or indexing.</exception>
    /// <exception cref="IOException">Original input access or terminal position restoration fails.</exception>
    /// <remarks>After admission, parser failures remain primary if restoring the former terminal position also fails;
    /// the independent restoration failure is attached to that original exception. Required script-body and token
    /// allocations remain owned by the parsed document; there is no complete encoded-source array.</remarks>
    private static QbFile ParseSectionedInput(Stream stream, BorrowedBinaryReader reader, long capturedEnd, string fileName,
        bool sectionedWideStrings)
    {
        var buffer = new byte[(int)Math.Min(reader.Length, QbTokenInput.WindowSize)];
        for (long offset = 0; offset < reader.Length;)
        {
            var count = (int)Math.Min(buffer.Length, reader.Length - offset);
            reader.Read(offset, buffer.AsSpan(0, count));
            offset += count;
        }
        reader.CheckCancellation();
        try
        {
            var tokens = QbSectionParser.ParseToTokens(reader, fileName, sectionedWideStrings);
            reader.CheckCancellation();
            var parsed = FromTokens(tokens, fileName);
            reader.CheckCancellation();
            stream.Position = capturedEnd;
            return parsed;
        }
        catch (Exception failure)
        {
            try
            {
                if (stream.Position != capturedEnd)
                {
                    stream.Position = capturedEnd;
                }
            }
            catch (Exception restoreFailure)
            {
                if (!ReferenceEquals(failure, restoreFailure))
                {
                    failure.Data["QbFile.SectionedPositionRestoreFailure"] = restoreFailure;
                }
            }
            throw;
        }
    }

    /// <summary>
    ///     Parses the late legacy bytecode variant whose scripts use the
    ///     three-byte fast-if/fast-else operands also used inside sectioned QB.
    ///     Kept opt-in because older files may contain trailing data after an
    ///     ordinary EOF token and the generic parser deliberately preserves its
    ///     long-standing interpretation.
    /// </summary>
    internal static QbFile ParseLegacyFastBranches(byte[] data, string fileName = "")
    {
        ArgumentNullException.ThrowIfNull(data);
        if (QbSectionParser.IsSectionedQb(data))
        {
            throw new InvalidDataException("Legacy fast-branch parsing does not accept sectioned QB files");
        }

        return FromTokens(QbTokenizer.Tokenize(data, false, (false, false, false)), fileName);
    }

    private static QbFile FromTokens(List<QbToken> tokens, string fileName, QbDialect dialect = QbDialect.Standard)
    {
        var localNames = CollectChecksumNames(tokens);
        var items = IndexTopLevelItems(tokens, localNames, dialect);

        return new QbFile
        {
            FileName = fileName,
            Dialect = dialect,
            Tokens = tokens,
            LocalNames = localNames,
            Items = items
        };
    }

    /// <summary>
    ///     Tokenizes a decompressed THAW-generation script body. Token payloads are
    ///     little-endian on every platform (the GC port never byte-swapped the script
    ///     bytecode), but token 0x4A embeds sectioned structs in the FILE's byte order
    ///     and info encoding, so that context is threaded through separately.
    /// </summary>
    internal static List<QbToken> TokenizeScriptBody(byte[] body, bool structsBigEndian, bool newEncoding,
        bool ps3WideStrings = false, CancellationToken cancellationToken = default)
    {
        return QbTokenizer.Tokenize(body, false, (structsBigEndian, newEncoding, ps3WideStrings), cancellationToken: cancellationToken);
    }

    /// <summary>
    ///     Pass 1b: Collect CHECKSUM_NAME pairs from the token list.
    /// </summary>
    private static Dictionary<uint, string> CollectChecksumNames(List<QbToken> tokens)
    {
        var names = new Dictionary<uint, string>();
        foreach (var t in tokens.Where(static token => token is { Type: QbTokenType.ChecksumName, StringValue: not null }))
        {
            names.TryAdd(t.NameChecksum, t.StringValue!);
        }

        return names;
    }

    /// <summary>
    ///     Pass 2: Index top-level items (scripts and global assignments).
    ///     Top-level structure from ParseQB in parse.cpp:
    ///     NAME EQUALS value... ENDOFLINE  → Global
    ///     KEYWORD_SCRIPT NAME body... KEYWORD_ENDSCRIPT → Script
    /// </summary>
    private static List<QbItem> IndexTopLevelItems(
        List<QbToken> tokens, Dictionary<uint, string> localNames, QbDialect dialect)
    {
        var items = new List<QbItem>();
        var i = 0;

        while (i < tokens.Count)
        {
            var t = tokens[i];

            // Skip line separators, debug info, and checksum name registrations
            if (t.Type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber
                or QbTokenType.ChecksumName or QbTokenType.DebugInfo)
            {
                i++;
                continue;
            }

            if (t.Type == QbTokenType.EndOfFile)
            {
                break;
            }

            // Global: NAME = value... (terminated by ENDOFLINE or next top-level token)
            if (t.Type == QbTokenType.Name)
            {
                var nameChecksum = t.NameChecksum;
                var startIdx = i;

                // Skip to end of this assignment (find ENDOFLINE at nesting depth 0)
                var depth = 0;
                i++;
                while (i < tokens.Count)
                {
                    var ct = tokens[i];
                    if (ct.Type is QbTokenType.StartStruct or QbTokenType.StartArray)
                    {
                        depth++;
                    }
                    else if (ct.Type is QbTokenType.EndStruct or QbTokenType.EndArray)
                    {
                        depth--;
                    }
                    else if (depth <= 0 && (ct.Type == QbTokenType.EndOfLine
                        || dialect == QbDialect.Thps4 && ct.Type == QbTokenType.EndOfLineNumber))
                    {
                        i++; // Include the ENDOFLINE
                        break;
                    }
                    else if (ct.Type == QbTokenType.EndOfFile)
                    {
                        break;
                    }

                    i++;
                }

                items.Add(new QbItem
                {
                    Kind = QbItemKind.Global,
                    NameChecksum = nameChecksum,
                    Name = ResolveName(nameChecksum, localNames),
                    StartTokenIndex = startIdx,
                    EndTokenIndex = i
                });
                continue;
            }

            // Script: KEYWORD_SCRIPT NAME body... KEYWORD_ENDSCRIPT
            if (t.Type == QbTokenType.KeywordScript)
            {
                var startIdx = i;
                i++; // Skip KEYWORD_SCRIPT

                uint nameChecksum = 0;
                if (i < tokens.Count && tokens[i].Type == QbTokenType.Name)
                {
                    nameChecksum = tokens[i].NameChecksum;
                    i++;
                }

                // Find matching KEYWORD_ENDSCRIPT
                while (i < tokens.Count && tokens[i].Type != QbTokenType.KeywordEndScript)
                {
                    i++;
                }

                if (i < tokens.Count)
                {
                    i++; // Include KEYWORD_ENDSCRIPT
                }

                items.Add(new QbItem
                {
                    Kind = QbItemKind.Script,
                    NameChecksum = nameChecksum,
                    Name = ResolveName(nameChecksum, localNames),
                    StartTokenIndex = startIdx,
                    EndTokenIndex = i
                });
                continue;
            }

            // Unknown top-level token — skip it
            i++;
        }

        return items;
    }

    private static string? ResolveName(uint checksum, Dictionary<uint, string> localNames)
    {
        if (checksum == 0)
        {
            return null;
        }

        if (localNames.TryGetValue(checksum, out var local))
        {
            return local;
        }

        return QbKey.QbKey.TryResolve(checksum);
    }
}
