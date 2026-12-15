using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Reads classic QB tokens and sectioned script bodies using their original operand layouts.</summary>
internal static class QbTokenizer
{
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
    internal static List<QbToken> Tokenize(
        byte[] data, bool bigEndian, (bool BigEndian, bool NewEncoding, bool Ps3WideStrings)? inlineStructs,
        CancellationToken cancellationToken = default)
    {
        var input = new QbTokenInput(data, cancellationToken);
        return Tokenize(ref input, bigEndian, inlineStructs);
    }

    /// <summary>Measures the script body at the start of some bytes, through its closing "endscript".</summary>
    /// <param name="data">The body, with any other data behind it.</param>
    /// <param name="inlineStructs">The sectioned-body dialect and encoding.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The body's byte length, or zero when it is never closed.</returns>
    internal static int ScriptBodyLength(byte[] data, (bool BigEndian, bool NewEncoding, bool Ps3WideStrings) inlineStructs,
        CancellationToken cancellationToken)
    {
        var input = new QbTokenInput(data, cancellationToken);
        return Tokenize(ref input, false, inlineStructs, singleScript: true) is [.., { Type: QbTokenType.KeywordEndScript } last]
            ? (int)last.Offset + 1
            : 0;
    }

    /// <summary>Runs the existing token grammar over borrowed bytes or a bounded stream window.</summary>
    /// <param name="data">The synchronous borrowed input; byte-backed callers retain their original inline-struct payload.</param>
    /// <param name="bigEndian">The original scalar byte-order policy.</param>
    /// <param name="inlineStructs">The existing optional sectioned-body dialect and encoding.</param>
    /// <param name="singleScript">Stops behind the "endscript" that closes the body the input starts in.</param>
    /// <returns>The original token sequence, including its truncation and resynchronization behavior.</returns>
    internal static List<QbToken> Tokenize(
        ref QbTokenInput data, bool bigEndian, (bool BigEndian, bool NewEncoding, bool Ps3WideStrings)? inlineStructs,
        bool singleScript = false)
    {
        var tokens = new List<QbToken>();
        var innerScripts = 0;
        var pos = 0;
        var length = data.Length;
        // A script's first line ending says which compiler wrote it. THPS3 and THPS4 number their lines and store
        // random choices without weights. THUG and later games do neither. No shipped script mixes the two endings.
        bool? numberedLines = inlineStructs is null ? null : false;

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
                    data.OriginalBytes, pos + 1, structContext.BigEndian, structContext.NewEncoding, tokens,
                    structContext.Ps3WideStrings, data.CancellationToken);
                continue;
            }

            if (tokenByte is 0x47 or 0x48 or 0x49)
            {
                // THUG2 scripts and sectioned script bodies both carry a u16 runtime skip.
                // Emit if/else for their fast variants. Case/default already have their own tokens.
                if (pos + 3 > length)
                {
                    return tokens;
                }

                if (tokenByte != 0x49)
                {
                    tokens.Add(new QbToken
                    {
                        Type = tokenByte == 0x47 ? QbTokenType.KeywordIf : QbTokenType.KeywordElse,
                        Offset = pos,
                        IsFastBranch = true
                    });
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
            if (type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber)
            {
                numberedLines ??= type == QbTokenType.EndOfLineNumber;
            }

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
                    if (singleScript && type == QbTokenType.KeywordEndScript && innerScripts-- == 0)
                    {
                        return tokens;
                    }

                    innerScripts += type == QbTokenType.KeywordScript ? 1 : 0;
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

                // Scripts with numbered lines have only a signed offset per choice. The others put a u16
                // weight per choice before the offsets.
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

                    var hasWeights = numberedLines is not true;
                    var weightBytes = hasWeights ? sizeof(ushort) * numItems : 0;
                    var randomSize = 5 + weightBytes + sizeof(int) * numItems;
                    if (randomSize > length - pos)
                    {
                        return tokens;
                    }

                    token.RandomItemCount = numItems;
                    var items = new (ushort Weight, int JumpOffset)[numItems];
                    var weightBase = pos + 5;
                    var offsetBase = weightBase + weightBytes;
                    for (var i = 0; i < numItems; i++)
                    {
                        items[i] = (
                            hasWeights ? ReadU16(ref data, weightBase + 2 * i, bigEndian) : (ushort)1,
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
}
