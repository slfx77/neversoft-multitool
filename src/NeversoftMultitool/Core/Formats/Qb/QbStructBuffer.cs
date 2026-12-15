namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>
///     Reader for the CStruct/CArray binary stream produced by the engine's
///     <c>WriteToBuffer</c> serializers (THUG source <c>Gel/Scripting/utils.cpp</c>).
///     A struct is a sequence of components terminated by <c>ESYMBOLTYPE_NONE</c> (0);
///     each component is a type byte + u32 name checksum + type-dependent value.
///     Small integers/zero floats are width-compressed via dedicated symbol types.
///     Arrays are <c>elemType(u8) + count(u16)</c> + packed elements.
///     <para>
///         THUG2's cutscene "cifstruct" payloads (ext key 0x508AE2F2 = QbKey("cifstruct"))
///         ship in this format. The name-compression path (type-byte bits 7/6 index the
///         <c>WriteToBuffer_CompressionLookupTable_8/16</c> script arrays) is only taken by
///         in-game senders — the PC build tools write full names (<c>__PLAT_WN32__</c>
///         branch). It is rejected unless the caller supplies the writing game's own tables
///         (<see cref="QbStructNameTables" />): memory-card saves need both, Downhill Jam Wii
///         ghost appearances the 8-bit one.
///     </para>
/// </summary>
public static class QbStructBuffer
{
    private const int MaxNestingDepth = 64;

    // ESymbolType (THUG Gel/Scripting/symboltype.h)
    private const byte TypeNone = 0;
    private const byte TypeInteger = 1;
    private const byte TypeFloat = 2;
    private const byte TypeString = 3;
    private const byte TypeLocalString = 4;
    private const byte TypePair = 5;
    private const byte TypeVector = 6;
    private const byte TypeStructure = 10;
    private const byte TypeArray = 12;
    private const byte TypeName = 13;
    private const byte TypeIntegerOneByte = 14;
    private const byte TypeIntegerTwoBytes = 15;
    private const byte TypeUnsignedIntegerOneByte = 16;
    private const byte TypeUnsignedIntegerTwoBytes = 17;
    private const byte TypeZeroInteger = 18;
    private const byte TypeZeroFloat = 19;
    private const byte MaskNameLookup8 = 0x80; // the name is a u8 index into the 8-bit table
    private const byte MaskNameLookup16 = 0x40; // the name is a u16 index into the 16-bit table
    private const byte MaskNameLookup = MaskNameLookup8 | MaskNameLookup16;

    /// <summary>
    ///     Parses a complete serialized struct; throws <see cref="InvalidDataException" />
    ///     if the stream is malformed or does not end exactly at the buffer end.
    /// </summary>
    /// <param name="data">Borrowed complete encoded struct; encoded bytes are not copied.</param>
    /// <returns>The decoded components and their nested values.</returns>
    public static List<Component> Parse(ReadOnlySpan<byte> data)
    {
        Span<byte> scratch = stackalloc byte[QbStructBufferCursor.ScalarScratchLength];
        var cursor = new QbStructBufferCursor(data, scratch);
        return Parse(ref cursor, null);
    }

    /// <summary>Parses an appearance with the explicitly supplied original 8-bit name table.</summary>
    /// <param name="data">Borrowed complete encoded struct.</param>
    /// <param name="nameTable8">Source-owned checksum table, retained unchanged throughout this call.</param>
    /// <returns>Detached components with compressed names resolved to their original checksums.</returns>
    internal static List<Component> Parse(ReadOnlySpan<byte> data, IReadOnlyList<uint> nameTable8)
    {
        ArgumentNullException.ThrowIfNull(nameTable8);
        if (nameTable8.Count is < 1 or > QbStructNameTables.MaximumNames8)
        {
            throw new ArgumentException("The 8-bit name table must contain 1 to 256 checksums.", nameof(nameTable8));
        }
        return Parse(data, new QbStructNameTables(nameTable8, []));
    }

    /// <summary>Parses a struct written by a game whose name tables are supplied.</summary>
    /// <param name="data">Borrowed complete encoded struct.</param>
    /// <param name="names">The writing game's name tables.</param>
    /// <returns>Detached components with compressed names resolved to their original checksums.</returns>
    internal static List<Component> Parse(ReadOnlySpan<byte> data, QbStructNameTables names)
    {
        ArgumentNullException.ThrowIfNull(names);
        Span<byte> scratch = stackalloc byte[QbStructBufferCursor.ScalarScratchLength];
        var cursor = new QbStructBufferCursor(data, scratch);
        return Parse(ref cursor, names);
    }

    /// <summary>
    ///     Parses the borrowed readable, seekable stream from its current position to its
    ///     captured end. Leaves it open and positioned at that end on success. A failure
    ///     leaves the position reached by the last read or seek; I/O failures are not translated
    ///     into format errors. The caller must keep the input unchanged and exclusively owned
    ///     while parsing. Strings may reread their encoded range without retaining it.
    /// </summary>
    /// <param name="stream">Borrowed stream containing one complete serialized struct.</param>
    /// <returns>The decoded components and their nested values.</returns>
    /// <exception cref="ArgumentNullException">The input is null.</exception>
    /// <exception cref="ArgumentException">The input is not readable and seekable or starts beyond its end.</exception>
    /// <exception cref="InvalidDataException">The struct is malformed or has trailing bytes.</exception>
    /// <exception cref="IOException">The borrowed source fails during a read or seek.</exception>
    public static List<Component> Parse(Stream stream)
    {
        Span<byte> scratch = stackalloc byte[QbStructBufferCursor.ScalarScratchLength];
        var cursor = new QbStructBufferCursor(stream, scratch);
        return Parse(ref cursor, null);
    }

    /// <summary>Runs the same component grammar and exact-end check over either borrowed transport.</summary>
    /// <param name="cursor">Encoded cursor, advanced only for consumed grammar values.</param>
    /// <param name="names">The writing game's name tables, or null to reject compressed names.</param>
    /// <returns>The decoded root components.</returns>
    private static List<Component> Parse(ref QbStructBufferCursor cursor, QbStructNameTables? names)
    {
        var components = ParseStruct(ref cursor, 0, names);
        if (cursor.Remaining != 0)
        {
            throw new InvalidDataException($"{cursor.Remaining} trailing bytes after struct");
        }

        return components;
    }

    /// <summary>Reads named components until their NONE terminator, retaining original symbol and nesting rules.</summary>
    /// <param name="cursor">Borrowed transport positioned at the struct's first component.</param>
    /// <param name="depth">Current nested struct or array depth.</param>
    /// <param name="names">Optional name tables shared by nested values.</param>
    /// <returns>The decoded named components.</returns>
    private static List<Component> ParseStruct(ref QbStructBufferCursor cursor, int depth,
        QbStructNameTables? names)
    {
        EnsureNestingDepth(depth);
        var components = new List<Component>();
        while (true)
        {
            if (cursor.Remaining == 0)
            {
                throw new InvalidDataException("unterminated struct");
            }

            var type = cursor.PeekByte();
            if (type == TypeNone)
            {
                cursor.Slice(1);
                return components;
            }

            if ((type & MaskNameLookup) != 0 && (names is null || (type & MaskNameLookup) == MaskNameLookup))
            {
                throw new InvalidDataException(
                    $"compression-table name at 0x{cursor.Position:X} (type byte 0x{type:X2}) — tables are game data");
            }

            uint name;
            if ((type & MaskNameLookup8) != 0)
            {
                name = LookUp(names!.Names8, cursor.Slice(2)[1]);
                type &= MaskNameLookup8 ^ 0xFF;
            }
            else if ((type & MaskNameLookup16) != 0)
            {
                name = LookUp(names!.Names16, BitConverter.ToUInt16(cursor.Slice(3)[1..]));
                type &= MaskNameLookup16 ^ 0xFF;
            }
            else
            {
                if (cursor.Remaining < 5)
                {
                    throw new InvalidDataException("truncated component header");
                }
                name = BitConverter.ToUInt32(cursor.Slice(5)[1..]);
            }

            object? value;
            var isName = false;
            switch (type)
            {
                case TypeInteger:
                    value = BitConverter.ToInt32(cursor.Slice(4));
                    break;
                case TypeFloat:
                    value = BitConverter.ToSingle(cursor.Slice(4));
                    break;
                case TypeString:
                case TypeLocalString:
                    value = cursor.ReadCString();
                    break;
                case TypePair:
                    {
                        var s = cursor.Slice(8);
                        value = new[] { BitConverter.ToSingle(s), BitConverter.ToSingle(s[4..]) };
                        break;
                    }
                case TypeVector:
                    {
                        var s = cursor.Slice(12);
                        value = new[]
                        {
                        BitConverter.ToSingle(s), BitConverter.ToSingle(s[4..]), BitConverter.ToSingle(s[8..])
                    };
                        break;
                    }
                case TypeStructure:
                    value = ParseStruct(ref cursor, depth + 1, names);
                    break;
                case TypeArray:
                    value = ParseArray(ref cursor, depth + 1, names);
                    break;
                case TypeName:
                    value = BitConverter.ToUInt32(cursor.Slice(4));
                    isName = true;
                    break;
                case TypeIntegerOneByte:
                    value = (int)(sbyte)cursor.Slice(1)[0];
                    break;
                case TypeIntegerTwoBytes:
                    value = (int)BitConverter.ToInt16(cursor.Slice(2));
                    break;
                case TypeUnsignedIntegerOneByte:
                    value = (int)cursor.Slice(1)[0];
                    break;
                case TypeUnsignedIntegerTwoBytes:
                    value = (int)BitConverter.ToUInt16(cursor.Slice(2));
                    break;
                case TypeZeroInteger:
                    value = 0;
                    break;
                case TypeZeroFloat:
                    value = 0f;
                    break;
                default:
                    throw new InvalidDataException($"unknown component type {type} at 0x{cursor.Position - 5:X}");
            }

            components.Add(new Component { NameChecksum = name, Value = value, IsNameValue = isName });
        }
    }

    private static uint LookUp(IReadOnlyList<uint> table, int index) => index < table.Count
        ? table[index]
        : throw new InvalidDataException($"name-table index {index} is outside the original table");

    /// <summary>Reads the original homogeneous-array grammar with the shared nesting limit.</summary>
    /// <param name="cursor">Borrowed transport positioned at the array header.</param>
    /// <param name="depth">Current nested struct or array depth.</param>
    /// <param name="names">Optional name tables shared by nested values.</param>
    /// <returns>The element type and decoded values in source order.</returns>
    private static Array ParseArray(ref QbStructBufferCursor cursor, int depth, QbStructNameTables? names)
    {
        EnsureNestingDepth(depth);
        var header = cursor.Slice(3);
        var elemType = header[0];
        int count = BitConverter.ToUInt16(header[1..]);
        if (elemType == TypeNone && count != 0)
        {
            throw new InvalidDataException($"NONE array declares nonzero element count {count}");
        }

        var array = new Array { ElementType = elemType };
        for (var i = 0; i < count; i++)
        {
            switch (elemType)
            {
                case TypeInteger:
                    array.Elements.Add(BitConverter.ToInt32(cursor.Slice(4)));
                    break;
                case TypeName:
                    array.Elements.Add(BitConverter.ToUInt32(cursor.Slice(4)));
                    break;
                case TypeFloat:
                    array.Elements.Add(BitConverter.ToSingle(cursor.Slice(4)));
                    break;
                case TypeString:
                case TypeLocalString:
                    array.Elements.Add(cursor.ReadCString());
                    break;
                case TypePair:
                    {
                        var s = cursor.Slice(8);
                        array.Elements.Add(new[] { BitConverter.ToSingle(s), BitConverter.ToSingle(s[4..]) });
                        break;
                    }
                case TypeVector:
                    {
                        var s = cursor.Slice(12);
                        array.Elements.Add(new[]
                        {
                        BitConverter.ToSingle(s), BitConverter.ToSingle(s[4..]), BitConverter.ToSingle(s[8..])
                    });
                        break;
                    }
                case TypeStructure:
                    array.Elements.Add(ParseStruct(ref cursor, depth + 1, names));
                    break;
                case TypeArray:
                    array.Elements.Add(ParseArray(ref cursor, depth + 1, names));
                    break;
                case TypeNone:
                    break;
                default:
                    throw new InvalidDataException($"unknown array element type {elemType} at 0x{cursor.Position:X}");
            }
        }

        return array;
    }

    /// <summary>Rejects nesting deeper than the existing bounded grammar permits.</summary>
    /// <param name="depth">Current struct or array depth.</param>
    private static void EnsureNestingDepth(int depth)
    {
        if (depth > MaxNestingDepth)
        {
            throw new InvalidDataException(
                $"serialized struct nesting exceeds the limit of {MaxNestingDepth}");
        }
    }

    /// <summary>One named component of a serialized struct.</summary>
    public sealed class Component
    {
        public uint NameChecksum { get; init; }

        /// <summary>
        ///     int / float / string / float[2] (pair) / float[3] (vector) /
        ///     uint (name checksum) / List&lt;Component&gt; (structure) / Array.
        /// </summary>
        public object? Value { get; init; }

        /// <summary>True when the value is a NAME (QbKey checksum) reference.</summary>
        public bool IsNameValue { get; init; }
    }

    /// <summary>A serialized CArray: homogeneous elements of one symbol type.</summary>
    public sealed class Array
    {
        public byte ElementType { get; init; }
        public List<object?> Elements { get; init; } = [];
    }
}
