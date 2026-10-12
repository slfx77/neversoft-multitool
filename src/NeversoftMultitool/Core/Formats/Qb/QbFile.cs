using System.Buffers.Binary;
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
        return Parse(data, Path.GetFileName(path));
    }

    /// <summary>
    ///     Parse a QB file from a byte array.
    /// </summary>
    public static QbFile Parse(byte[] data, string fileName = "")
    {
        var tokens = QbSectionParser.IsSectionedQb(data)
            ? QbSectionParser.ParseToTokens(data)
            : TokenizeAll(data, false, null);
        return FromTokens(tokens, fileName);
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
    {
        ArgumentNullException.ThrowIfNull(stream);
        cancellationToken.ThrowIfCancellationRequested();
        var reader = new BorrowedBinaryReader(stream, cancellationToken);
        var capturedEnd = checked(stream.Position + reader.Length);
        if (reader.Length > int.MaxValue)
        {
            throw new NotSupportedException("QB input exceeds the supported encoded-input extent.");
        }

        if (reader.Length >= 28)
        {
            Span<byte> prefix = stackalloc byte[28];
            reader.Read(0, prefix);
            if (QbSectionParser.IsSectionedQb(prefix.ToArray()))
            {
                return ParseSectionedInput(stream, reader, capturedEnd, fileName);
            }
        }

        var input = new QbTokenInput(reader);
        try
        {
            var tokens = TokenizeAll(ref input, false, null);
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = FromTokens(tokens, fileName);
            cancellationToken.ThrowIfCancellationRequested();
            return parsed;
        }
        finally
        {
            input.Dispose();
        }
    }

    /// <summary>Retains complete-source read admission while parsing sectioned values from bounded borrowed ranges.</summary>
    /// <param name="stream">The original caller-owned cursor; its lifetime is never released here.</param>
    /// <param name="reader">The captured remaining extent and original cancellation token.</param>
    /// <param name="capturedEnd">The absolute end position retained by the former complete encoded read.</param>
    /// <param name="fileName">The unchanged source identity in the returned document.</param>
    /// <returns>The same synthesized tokens, names and top-level items.</returns>
    /// <exception cref="EndOfStreamException">Any byte of the captured extent is unavailable, including ignored trailing bytes.</exception>
    /// <exception cref="InvalidDataException">The original sectioned header, pointers or values are invalid.</exception>
    /// <exception cref="OperationCanceledException">The original token cancels validation, value reads or indexing.</exception>
    /// <exception cref="IOException">Original input access or terminal position restoration fails.</exception>
    /// <remarks>After admission, parser failures remain primary if restoring the former terminal position also fails;
    /// the independent restoration failure is attached to that original exception. Required script-body and token
    /// allocations remain owned by the parsed document; there is no complete encoded-source array.</remarks>
    private static QbFile ParseSectionedInput(Stream stream, BorrowedBinaryReader reader, long capturedEnd, string fileName)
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
            var tokens = QbSectionParser.ParseToTokens(reader);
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

        return FromTokens(TokenizeAll(data, false, (false, false)), fileName);
    }

    private static QbFile FromTokens(List<QbToken> tokens, string fileName)
    {
        var localNames = CollectChecksumNames(tokens);
        var items = IndexTopLevelItems(tokens, localNames);

        return new QbFile
        {
            FileName = fileName,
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
    internal static List<QbToken> TokenizeScriptBody(byte[] body, bool structsBigEndian, bool newEncoding)
    {
        return TokenizeAll(body, false, (structsBigEndian, newEncoding));
    }

    /// <summary>Reads an unsigned token scalar using its original byte order.</summary>
    /// <param name="data">The borrowed tokenizer input.</param>
    /// <param name="pos">The payload-relative scalar offset.</param>
    /// <param name="bigEndian">Whether the scalar is encoded in big-endian order.</param>
    /// <returns>The unchanged decoded scalar.</returns>
    private static uint ReadU32(ref QbTokenInput data, int pos, bool bigEndian)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        data.Read(pos, bytes);
        return bigEndian
            ? BinaryPrimitives.ReadUInt32BigEndian(bytes)
            : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    /// <summary>Preserves the signed interpretation of an encoded token scalar.</summary>
    /// <param name="data">The borrowed tokenizer input.</param>
    /// <param name="pos">The payload-relative scalar offset.</param>
    /// <param name="bigEndian">Whether the scalar is encoded in big-endian order.</param>
    /// <returns>The unchanged decoded scalar.</returns>
    private static int ReadI32(ref QbTokenInput data, int pos, bool bigEndian)
    {
        return (int)ReadU32(ref data, pos, bigEndian);
    }

    /// <summary>Preserves the original IEEE 754 token value.</summary>
    /// <param name="data">The borrowed tokenizer input.</param>
    /// <param name="pos">The payload-relative scalar offset.</param>
    /// <param name="bigEndian">Whether the scalar is encoded in big-endian order.</param>
    /// <returns>The unchanged decoded scalar.</returns>
    private static float ReadF32(ref QbTokenInput data, int pos, bool bigEndian)
    {
        return BitConverter.Int32BitsToSingle(ReadI32(ref data, pos, bigEndian));
    }

    /// <summary>Reads a random-choice weight using its original byte order.</summary>
    /// <param name="data">The borrowed tokenizer input.</param>
    /// <param name="pos">The payload-relative scalar offset.</param>
    /// <param name="bigEndian">Whether the scalar is encoded in big-endian order.</param>
    /// <returns>The unchanged decoded scalar.</returns>
    private static ushort ReadU16(ref QbTokenInput data, int pos, bool bigEndian)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ushort)];
        data.Read(pos, bytes);
        return bigEndian
            ? BinaryPrimitives.ReadUInt16BigEndian(bytes)
            : BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    }

    /// <summary>
    ///     Pass 1: Walk the byte stream and produce a flat list of parsed tokens.
    ///     Token sizes from skiptoken.cpp. <paramref name="inlineStructs" /> is
    ///     non-null only for THAW-generation script bodies, enabling token 0x4A
    ///     (inline struct) with the file's byte order and info encoding.
    /// </summary>
    private static List<QbToken> TokenizeAll(
        byte[] data, bool bigEndian, (bool BigEndian, bool NewEncoding)? inlineStructs)
    {
        var input = new QbTokenInput(data);
        return TokenizeAll(ref input, bigEndian, inlineStructs);
    }

    /// <summary>Runs the existing token grammar over borrowed bytes or a bounded stream window.</summary>
    /// <param name="data">The synchronous borrowed input; byte-backed callers retain their original inline-struct payload.</param>
    /// <param name="bigEndian">The original scalar byte-order policy.</param>
    /// <param name="inlineStructs">The existing optional sectioned-body dialect and encoding.</param>
    /// <returns>The original token sequence, including its truncation and resynchronization behavior.</returns>
    private static List<QbToken> TokenizeAll(
        ref QbTokenInput data, bool bigEndian, (bool BigEndian, bool NewEncoding)? inlineStructs)
    {
        var tokens = new List<QbToken>();
        var pos = 0;
        var length = data.Length;

        while (pos < length)
        {
            var tokenByte = data.ReadByte(pos);
            if (tokenByte == 0x4A && inlineStructs is { } structContext)
            {
                // THAW-generation inline struct: u16 length, pad to 4, serialized struct.
                if (pos + 3 > length)
                {
                    break;
                }

                pos = QbSectionParser.EmitInlineStruct(
                    data.OriginalBytes, pos + 1, structContext.BigEndian, structContext.NewEncoding, tokens);
                continue;
            }

            if (tokenByte is 0x47 or 0x48 && inlineStructs is not null)
            {
                // THAW-generation fast branch: if (0x47) / else (0x48) with a u16
                // runtime skip offset. Explicit endif tokens still close the blocks,
                // so the offset is redundant for decompilation.
                if (pos + 3 > length)
                {
                    return tokens;
                }

                tokens.Add(new QbToken
                {
                    Type = tokenByte == 0x47 ? QbTokenType.KeywordIf : QbTokenType.KeywordElse,
                    Offset = pos
                });
                pos += 3;
                continue;
            }

            if (tokenByte == 0x49 && inlineStructs is not null)
            {
                // THAW-generation fast case-branch operand (u16 runtime skip after a
                // case/default keyword) — structural keywords are emitted separately.
                if (pos + 3 > length)
                {
                    return tokens;
                }

                pos += 3;
                continue;
            }

            if (tokenByte > 68)
            {
                // Unknown token — skip byte (resync strategy from Python parser)
                pos++;
                continue;
            }

            var type = (QbTokenType)tokenByte;
            var token = new QbToken { Type = type, Offset = pos };

            switch (type)
            {
                case QbTokenType.EndOfFile:
                    tokens.Add(token);
                    return tokens;

                // 1-byte tokens (no payload)
                case QbTokenType.EndOfLine:
                case QbTokenType.StartStruct:
                case QbTokenType.EndStruct:
                case QbTokenType.StartArray:
                case QbTokenType.EndArray:
                case QbTokenType.Equals:
                case QbTokenType.Dot:
                case QbTokenType.Comma:
                case QbTokenType.Minus:
                case QbTokenType.Add:
                case QbTokenType.Divide:
                case QbTokenType.Multiply:
                case QbTokenType.OpenParenth:
                case QbTokenType.CloseParenth:
                case QbTokenType.DebugInfo:
                case QbTokenType.SameAs:
                case QbTokenType.LessThan:
                case QbTokenType.LessThanEqual:
                case QbTokenType.GreaterThan:
                case QbTokenType.GreaterThanEqual:
                case QbTokenType.Array:
                case QbTokenType.KeywordBegin:
                case QbTokenType.KeywordRepeat:
                case QbTokenType.KeywordBreak:
                case QbTokenType.KeywordScript:
                case QbTokenType.KeywordEndScript:
                case QbTokenType.KeywordIf:
                case QbTokenType.KeywordElse:
                case QbTokenType.KeywordElseIf:
                case QbTokenType.KeywordEndIf:
                case QbTokenType.KeywordReturn:
                case QbTokenType.Undefined:
                case QbTokenType.KeywordAllArgs:
                case QbTokenType.Arg:
                case QbTokenType.Or:
                case QbTokenType.And:
                case QbTokenType.Xor:
                case QbTokenType.ShiftLeft:
                case QbTokenType.ShiftRight:
                case QbTokenType.KeywordRandomRange:
                case QbTokenType.KeywordRandomRange2:
                case QbTokenType.KeywordNot:
                case QbTokenType.KeywordAnd:
                case QbTokenType.KeywordOr:
                case QbTokenType.KeywordSwitch:
                case QbTokenType.KeywordEndSwitch:
                case QbTokenType.KeywordCase:
                case QbTokenType.KeywordDefault:
                case QbTokenType.Colon:
                case QbTokenType.At:
                    tokens.Add(token);
                    pos += 1;
                    break;

                // 5-byte tokens (1 + 4 bytes payload)
                case QbTokenType.Name:
                case QbTokenType.Enum:
                case QbTokenType.RuntimeCFunction:
                case QbTokenType.RuntimeMemberFunction:
                    if (pos + 5 > length)
                    {
                        return tokens;
                    }

                    token.NameChecksum = ReadU32(ref data, pos + 1, bigEndian);
                    tokens.Add(token);
                    pos += 5;
                    break;

                case QbTokenType.Integer:
                case QbTokenType.EndOfLineNumber:
                    if (pos + 5 > length)
                    {
                        return tokens;
                    }

                    token.IntValue = ReadI32(ref data, pos + 1, bigEndian);
                    tokens.Add(token);
                    pos += 5;
                    break;

                case QbTokenType.HexInteger:
                    if (pos + 5 > length)
                    {
                        return tokens;
                    }

                    token.HexValue = ReadU32(ref data, pos + 1, bigEndian);
                    tokens.Add(token);
                    pos += 5;
                    break;

                case QbTokenType.Float:
                    if (pos + 5 > length)
                    {
                        return tokens;
                    }

                    token.FloatValue = ReadF32(ref data, pos + 1, bigEndian);
                    tokens.Add(token);
                    pos += 5;
                    break;

                case QbTokenType.Jump:
                    if (pos + 5 > length)
                    {
                        return tokens;
                    }

                    token.JumpOffset = ReadI32(ref data, pos + 1, bigEndian);
                    tokens.Add(token);
                    pos += 5;
                    break;

                // 13-byte: VECTOR (1 + 3×f32)
                case QbTokenType.Vector:
                    if (pos + 13 > length)
                    {
                        return tokens;
                    }

                    token.FloatX = ReadF32(ref data, pos + 1, bigEndian);
                    token.FloatY = ReadF32(ref data, pos + 5, bigEndian);
                    token.FloatZ = ReadF32(ref data, pos + 9, bigEndian);
                    tokens.Add(token);
                    pos += 13;
                    break;

                // 9-byte: PAIR (1 + 2×f32)
                case QbTokenType.Pair:
                    if (pos + 9 > length)
                    {
                        return tokens;
                    }

                    token.FloatX = ReadF32(ref data, pos + 1, bigEndian);
                    token.FloatY = ReadF32(ref data, pos + 5, bigEndian);
                    tokens.Add(token);
                    pos += 9;
                    break;

                // Variable: STRING/LOCALSTRING (1 + u32 length + data)
                case QbTokenType.String:
                case QbTokenType.LocalString:
                    if (pos + 5 > length)
                    {
                        return tokens;
                    }

                    var strLen = (int)ReadU32(ref data, pos + 1, bigEndian);
                    if (strLen <= 0 || strLen > 100000 || pos + 5 + strLen > length)
                    {
                        pos++;
                        continue; // Corrupted — resync
                    }

                    token.StringValue = data.ReadAscii(pos + 5, strLen).TrimEnd('\0');
                    tokens.Add(token);
                    pos += 5 + strLen;
                    break;

                // Variable: CHECKSUM_NAME (1 + u32 checksum + null-terminated string)
                case QbTokenType.ChecksumName:
                    if (pos + 5 > length)
                    {
                        return tokens;
                    }

                    token.NameChecksum = ReadU32(ref data, pos + 1, bigEndian);
                    var nullPos = data.FindNull(pos + 5, Math.Min(513, length - (pos + 5)));
                    if (nullPos == -1 || nullPos - (pos + 5) > 512)
                    {
                        pos++;
                        continue; // Corrupted — resync
                    }

                    token.StringValue = data.ReadAscii(pos + 5, nullPos - (pos + 5));
                    tokens.Add(token);
                    pos = nullPos + 1;
                    break;

                // Variable: RANDOM variants (1 + u32 count + 2*count weights + 4*count offsets)
                case QbTokenType.KeywordRandom:
                case QbTokenType.KeywordRandom2:
                case QbTokenType.KeywordRandomNoRepeat:
                case QbTokenType.KeywordRandomPermute:
                    if (pos + 5 > length)
                    {
                        return tokens;
                    }

                    var numItems = (int)ReadU32(ref data, pos + 1, bigEndian);
                    if (numItems <= 0 || numItems > 10000)
                    {
                        pos++;
                        continue; // Corrupted
                    }

                    var randomSize = 5 + 2 * numItems + 4 * numItems;
                    if (pos + randomSize > length)
                    {
                        return tokens;
                    }

                    token.RandomItemCount = numItems;
                    var items = new (ushort Weight, int JumpOffset)[numItems];
                    var weightBase = pos + 5;
                    var offsetBase = weightBase + 2 * numItems;
                    for (var i = 0; i < numItems; i++)
                    {
                        items[i] = (
                            ReadU16(ref data, weightBase + 2 * i, bigEndian),
                            ReadI32(ref data, offsetBase + 4 * i, bigEndian)
                        );
                    }

                    token.RandomItems = items;
                    tokens.Add(token);
                    pos += randomSize;
                    break;

                default:
                    // Unknown — skip byte
                    pos++;
                    break;
            }
        }

        return tokens;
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
        List<QbToken> tokens, Dictionary<uint, string> localNames)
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
                    else if (ct.Type == QbTokenType.EndOfLine && depth <= 0)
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
