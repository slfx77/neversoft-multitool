using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Nds;

/// <summary>Writes small SDAT archives from explicitly chosen members and INFO/SYMB records.</summary>
internal sealed class SdatRetainedFixture
{
    /// <summary>Retains the authored bytes and coordinates used by malformed-fixture tests.</summary>
    /// <param name="bytes">The complete authored archive.</param>
    /// <param name="fatOffset">The absolute FAT start.</param>
    /// <param name="infoOffset">The optional INFO start.</param>
    /// <param name="symbolOffset">The optional SYMB start.</param>
    /// <param name="memberOffsets">Absolute payload starts in FAT order.</param>
    /// <param name="symbolPointers">Absolute SYMB pointer fields in caller record order.</param>
    /// <param name="nameOffsets">Absolute string starts or minus one for null names.</param>
    /// <param name="infoPointers">Absolute INFO pointer fields in caller record order.</param>
    private SdatRetainedFixture(byte[] bytes, int fatOffset, int infoOffset, int symbolOffset,
        int[] memberOffsets, int[] symbolPointers, int[] nameOffsets, int[] infoPointers)
    {
        Bytes = bytes;
        FatOffset = fatOffset;
        InfoOffset = infoOffset;
        SymbolOffset = symbolOffset;
        MemberOffsets = memberOffsets;
        SymbolPointers = symbolPointers;
        NameOffsets = nameOffsets;
        InfoPointers = infoPointers;
    }

    /// <summary>The complete independent encoded fixture.</summary>
    internal byte[] Bytes { get; }
    /// <summary>The authored absolute FAT block start.</summary>
    internal int FatOffset { get; }
    /// <summary>The authored INFO block start, or zero when absent.</summary>
    internal int InfoOffset { get; }
    /// <summary>The authored SYMB block start, or zero when absent.</summary>
    internal int SymbolOffset { get; }
    /// <summary>The authored absolute payload starts in FAT order.</summary>
    internal int[] MemberOffsets { get; }
    /// <summary>The authored absolute SYMB pointer fields in caller record order.</summary>
    internal int[] SymbolPointers { get; }
    /// <summary>The authored absolute names, or minus one for null pointers.</summary>
    internal int[] NameOffsets { get; }
    /// <summary>The authored absolute INFO pointer fields in caller record order.</summary>
    internal int[] InfoPointers { get; }

    /// <summary>Writes ordinary little-endian blocks without calling the production SDAT parser.</summary>
    /// <param name="payloads">Exact member bodies, retained in FAT order.</param>
    /// <param name="owners">Record kind ordinals, FAT references and names; kind order determines owner priority.</param>
    /// <param name="withInfo">Whether to include an INFO block.</param>
    /// <param name="withSymbols">Whether to include a SYMB block.</param>
    /// <returns>The authored bytes and independently recorded coordinates.</returns>
    internal static SdatRetainedFixture Create(byte[][] payloads,
        (int Kind, ushort FileId, string? Name)[]? owners = null, bool withInfo = true, bool withSymbols = true)
    {
        owners ??= [];
        foreach (var owner in owners)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(owner.Kind);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(owner.Kind, 7);
        }
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(new byte[64]);
        var blocks = new List<(int Offset, int Size)>();
        var symbolOffset = 0;
        var infoOffset = 0;
        var symbolPointers = new int[owners.Length];
        var nameOffsets = new int[owners.Length];
        Array.Fill(nameOffsets, -1);
        var infoPointers = new int[owners.Length];
        if (withSymbols)
        {
            symbolOffset = checked((int)output.Position);
            var block = WriteRecords("SYMB", owners, names: true);
            writer.Write(block.Bytes);
            blocks.Add((symbolOffset, block.Bytes.Length));
            for (var i = 0; i < owners.Length; i++)
            {
                symbolPointers[i] = symbolOffset + block.Pointers[i];
                nameOffsets[i] = block.Values[i] == 0 ? -1 : symbolOffset + block.Values[i];
            }
        }
        if (withInfo)
        {
            infoOffset = checked((int)output.Position);
            var block = WriteRecords("INFO", owners, names: false);
            writer.Write(block.Bytes);
            blocks.Add((infoOffset, block.Bytes.Length));
            for (var i = 0; i < owners.Length; i++)
            {
                infoPointers[i] = infoOffset + block.Pointers[i];
            }
        }
        var fatOffset = checked((int)output.Position);
        writer.Write("FAT "u8);
        writer.Write(checked((uint)(12 + payloads.Length * 16)));
        writer.Write(checked((uint)payloads.Length));
        writer.Write(new byte[payloads.Length * 16]);
        blocks.Add((fatOffset, 12 + payloads.Length * 16));
        var fileOffset = checked((int)output.Position);
        writer.Write("FILE"u8);
        writer.Write(0u);
        writer.Write(checked((uint)payloads.Length));
        var memberOffsets = new int[payloads.Length];
        for (var i = 0; i < payloads.Length; i++)
        {
            memberOffsets[i] = checked((int)output.Position);
            writer.Write(payloads[i]);
        }
        var fileSize = checked((int)output.Position - fileOffset);
        blocks.Add((fileOffset, fileSize));
        var bytes = output.ToArray();
        "SDAT"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 0xFEFF);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 0x0100);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), checked((uint)bytes.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), checked((ushort)blocks.Count));
        for (var i = 0; i < blocks.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16 + i * 8), checked((uint)blocks[i].Offset));
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20 + i * 8), checked((uint)blocks[i].Size));
        }
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(fileOffset + 4), checked((uint)fileSize));
        for (var i = 0; i < payloads.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(fatOffset + 12 + i * 16), checked((uint)memberOffsets[i]));
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(fatOffset + 16 + i * 16), checked((uint)payloads[i].Length));
        }
        return new SdatRetainedFixture(bytes, fatOffset, infoOffset, symbolOffset,
            memberOffsets, symbolPointers, nameOffsets, infoPointers);
    }

    /// <summary>Produces a small prefix describing one generated opaque member, without allocating its body.</summary>
    /// <param name="payloadLength">The total virtual member size.</param>
    /// <returns>The prefix and complete encoded source length.</returns>
    internal static (byte[] Prefix, long Length) Opaque(int payloadLength)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(payloadLength, 4);
        var fixture = Create([[0x5A, 0x5A, 0x5A, 0x5A]], withInfo: false, withSymbols: false);
        var length = fixture.MemberOffsets[0] + payloadLength;
        BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(8), checked((uint)length));
        BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(fixture.FatOffset + 16), checked((uint)payloadLength));
        BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(fixture.FatOffset + 32), checked((uint)(12 + payloadLength)));
        return (fixture.Bytes, length);
    }

    /// <summary>Encodes eight independent record tables and their chosen string or file-index records.</summary>
    /// <param name="magic">The block's four-byte name.</param>
    /// <param name="owners">Explicit caller records, grouped by fixed kind ordinal.</param>
    /// <param name="names">Whether the records contain strings instead of FAT indices.</param>
    /// <returns>Block bytes and the authored relative pointer and value coordinates.</returns>
    private static (byte[] Bytes, int[] Pointers, int[] Values) WriteRecords(string magic,
        (int Kind, ushort FileId, string? Name)[] owners, bool names)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes(magic));
        writer.Write(new byte[36]);
        var pointers = new int[owners.Length];
        var tables = new int[8];
        for (var kind = 0; kind < tables.Length; kind++)
        {
            var indices = Enumerable.Range(0, owners.Length).Where(i => owners[i].Kind == kind).ToArray();
            if (indices.Length == 0)
            {
                continue;
            }
            tables[kind] = checked((int)output.Position);
            writer.Write(checked((uint)indices.Length));
            foreach (var index in indices)
            {
                pointers[index] = checked((int)output.Position);
                writer.Write(0u);
            }
        }
        var values = new int[owners.Length];
        for (var i = 0; i < owners.Length; i++)
        {
            if (names && owners[i].Name is null)
            {
                continue;
            }
            values[i] = checked((int)output.Position);
            if (names)
            {
                writer.Write(Encoding.ASCII.GetBytes(owners[i].Name!));
                writer.Write((byte)0);
            }
            else
            {
                writer.Write(owners[i].FileId);
            }
        }
        var bytes = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), checked((uint)bytes.Length));
        for (var i = 0; i < tables.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + i * 4), checked((uint)tables[i]));
        }
        for (var i = 0; i < pointers.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(pointers[i]), checked((uint)values[i]));
        }
        return (bytes, pointers, values);
    }
}
