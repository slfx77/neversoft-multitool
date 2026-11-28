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
        QbDialect dialect = QbDialect.Standard, CancellationToken cancellationToken = default)
    {
        var input = new QbTokenInput(data, cancellationToken);
        return Tokenize(ref input, bigEndian, inlineStructs, dialect);
    }

    /// <summary>Runs the existing token grammar over borrowed bytes or a bounded stream window.</summary>
    /// <param name="data">The synchronous borrowed input; byte-backed callers retain their original inline-struct payload.</param>
    /// <param name="bigEndian">The original scalar byte-order policy.</param>
    /// <param name="inlineStructs">The existing optional sectioned-body dialect and encoding.</param>
    /// <param name="dialect">The asset owner's classic QB dialect. Sectioned scripts always use the standard layout.</param>
    /// <returns>The original token sequence, including its truncation and resynchronization behavior.</returns>
    internal static List<QbToken> Tokenize(
        ref QbTokenInput data, bool bigEndian, (bool BigEndian, bool NewEncoding, bool Ps3WideStrings)? inlineStructs, QbDialect dialect)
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
                    data.OriginalBytes, pos + 1, structContext.BigEndian, structContext.NewEncoding, tokens,
                    structContext.Ps3WideStrings, data.CancellationToken);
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

                // THPS4 retail Random, RandomNoRepeat and RandomPermute have only a signed offset per
                // choice. THUG and sectioned scripts add a u16 weight per choice before the offsets.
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

                    var hasWeights = dialect != QbDialect.Thps4 || type == QbTokenType.KeywordRandom2;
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
