// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Saves;

/// <summary>Builds small saves and park maps for the tests, so no real save is needed.</summary>
internal static class SaveBuilder
{
    /// <summary>Tables of two names each.</summary>
    internal static readonly QbStructNameTables Names = new([Key("alpha"), Key("beta")], [Key("gamma"), Key("delta")]);

    internal static uint Key(string name) => QbChecksum.HashLower(name);

    /// <summary>A struct: the encoded fields and the end mark.</summary>
    internal static byte[] Struct(params byte[][] fields) => [.. fields.SelectMany(static field => field), 0];

    /// <summary>A struct with its nested structs and lists, every name stored in full.</summary>
    internal static byte[] Struct(IReadOnlyList<QbStructBuffer.Component> fields) =>
        Struct([.. fields.Select(field =>
        {
            var (type, value) = Value(field.Value);
            return (byte[])[type, .. Word(field.NameChecksum), .. value];
        })]);

    /// <summary>A field whose name is stored in full.</summary>
    internal static byte[] Field(byte type, string name, params byte[] value) => [type, .. Word(Key(name)), .. value];

    internal static byte[] Word(uint value)
    {
        var bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    /// <summary>A save with both checksums set, followed by padding that is not zero.</summary>
    internal static byte[] Save(int version, byte[] summary, byte[] data)
    {
        byte[] file =
        [
            .. new byte[4], .. Word(NeversoftChecksum.Of(summary)), .. Word((uint)summary.Length),
            .. Word((uint)(NeversoftSaveHeader.Bytes + summary.Length + data.Length)), .. Word((uint)version), .. summary, .. data
        ];
        BinaryPrimitives.WriteUInt32LittleEndian(file, NeversoftChecksum.WithBlankField(file));
        return [.. file, 0x69, 0x69, 0x69, 0x69];
    }

    /// <summary>A version 20004 map with one raised floor cell, two pieces and one gap.</summary>
    internal static byte[] Map()
    {
        var map = new byte[ThugParkMap.BufferBytes];
        var floorAt = 92;
        var piecesAt = floorAt + 58 * 58;
        var gapAt = piecesAt + 16;
        BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(4), (ushort)(gapAt + 48));
        BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(6), 20004);
        map[8] = 3;
        new byte[] { 17, 18, 24, 26, 2, 0, 1, 0, 8 }.CopyTo(map, 12);
        Word(Key("noon")).CopyTo(map, 24);
        Encoding.Latin1.GetBytes("Test Park\0left over").CopyTo(map, 28);
        map[floorAt + 5 * 58 + 7] = 0xFE;
        Word(700u | 20u << 10 | 30u << 18).CopyTo(map, piecesAt);
        Word(1u | (16u + 2u) << 2).CopyTo(map, piecesAt + 4);
        Word(12u | 21u << 10 | 31u << 18).CopyTo(map, piecesAt + 8);
        Word(3u | (16u - 4u) << 2).CopyTo(map, piecesAt + 12);
        new byte[] { 20, 24, 9, 8, 30, 33, 0x12, 0x34, 0x21, 0 }.CopyTo(map, gapAt);
        Encoding.Latin1.GetBytes("Over it").CopyTo(map, gapAt + 10);
        BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(gapAt + 42), 500);
        Word(0x80).CopyTo(map, gapAt + 44);
        Sign(map);
        return map;
    }

    /// <summary>Sets a later map's checksum.</summary>
    internal static void Sign(byte[] map) =>
        BinaryPrimitives.WriteUInt32LittleEndian(map, NeversoftChecksum.Of(map.AsSpan(4)));

    /// <summary>The map as the list of integers a save stores it as.</summary>
    internal static byte[] MapField(byte[] map) =>
        Field(12, ThugPark.MapField, [1, .. BitConverter.GetBytes((ushort)(map.Length / 4)), .. map]);

    private static (byte Type, byte[] Bytes) Value(object? value) => value switch
    {
        int number => (1, BitConverter.GetBytes(number)),
        float number => (2, BitConverter.GetBytes(number)),
        string text => (3, Encoding.Latin1.GetBytes(text + "\0")),
        float[] numbers => ((byte)(numbers.Length == 2 ? 5 : 6), [.. numbers.SelectMany(BitConverter.GetBytes)]),
        uint name => (13, Word(name)),
        IReadOnlyList<QbStructBuffer.Component> fields => (10, Struct(fields)),
        QbStructBuffer.Array array => (12, List(array)),
        _ => throw new ArgumentException($"A save holds no '{value}'.", nameof(value))
    };

    // All elements have the type of the first one.
    private static byte[] List(QbStructBuffer.Array array)
    {
        var elements = array.Elements.Select(Value).ToArray();
        return [elements.Length == 0 ? (byte)0 : elements[0].Type, .. BitConverter.GetBytes((ushort)elements.Length),
            .. elements.SelectMany(element => element.Bytes)];
    }
}
