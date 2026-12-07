// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Finds the main-menu table and the character-viewer table in a Spider-Man shell.bin by their structure, so no
///     build's offsets are written down here.
/// </summary>
/// <remarks>
///     <para>
///         shell.bin is an overlay linked at address 0: every pointer word in it is an offset in the file, and the
///         loader adds the load address to the words that shell.rel lists. In the 2000-9-1 final shell.rel lists
///         0x196FC and 0x19704 (the first menu record's label and file) and 0x1AB1C, 0x1AB20 and 0x1AB44-0x1AB54 (the
///         first viewer row's name, model and five lists); a null list pointer is not listed. The overlay's code
///         forms its own addresses the same way: the viewer light is <c>lui 0x2; addiu -0x67CC</c>, shell+0x19834.
///     </para>
///     <para>
///         A menu record is 40 bytes whose words at +8 (label) and +16 (file) point to names, and whose id (+12) and
///         model (+20) fit the item's 16-bit fields. A viewer row is 0x44 bytes whose words at +0 (name) and +4
///         (model) point to names, whose type (+8) fits the item's 16-bit type, and whose five words at +40 to +56
///         are each null or point to 16-bit clip numbers ended by 0xFFFF. A name is 1 to 32 printable ASCII
///         characters and a NUL at a 4-byte aligned offset, as every string these tables point to is. A table is the
///         one run of at least four such records in a row; none, or two runs, give no table.
///     </para>
///     <para>
///         The tables found: the 2000-9-1 final, menu at shell+0x196F4 (8 records) and viewer at shell+0x1AB1C (27
///         rows); the 2000-6-12 prototype, shell+0x14DC4 (8) and shell+0x16458 (27); Enter Electro prototype, final
///         and rev1, menu at shell+0x13674, 0x13664 and 0x136B0 (8 each) and viewer at shell+0x13E0C, 0x13DFC and
///         0x13E48 (20 each). The 2000-4-29 prototype gives neither: its menu records are 64 bytes with the file
///         pointer at +8 and no label pointer (not read here), and no word of its shell.bin points to a figure's
///         model name. The 1999-12-15 prototype and the 2000-2-4 demo have no shell.bin.
///     </para>
/// </remarks>
internal static class PsxSpiderManShellTables
{
    /// <summary>The size of a main-menu record.</summary>
    private const int MenuRecordBytes = 40;

    /// <summary>The size of a character-viewer row.</summary>
    private const int ViewerRowBytes = 0x44;

    /// <summary>The fewest records in a row that make a table; the overlays hold 8 menu records and 20 or 27 rows.</summary>
    private const int MinimumRecords = 4;

    /// <summary>The longest name a record may point to; the longest in the overlays read is 19 characters.</summary>
    private const int MaximumNameLength = 32;

    /// <summary>The most clips a list may hold before its end marker; the longest in the overlays read holds 19.</summary>
    private const int MaximumClipsPerList = 64;

    /// <summary>The value that ends a clip list.</summary>
    private const ushort ClipListEnd = 0xFFFF;

    /// <summary>How many clip lists a viewer row holds.</summary>
    private const int ClipListCount = 5;

    /// <summary>The largest figure type: the constructor stores the type as a 16-bit item field.</summary>
    private const int MaximumType = 0xFFFF;

    private const int MenuLabel = 8;
    private const int MenuId = 12;
    private const int MenuFile = 16;
    private const int MenuModel = 20;
    private const int MenuAngleX = 24;
    private const int MenuAngleZ = 28;
    private const int MenuPositionY = 32;
    private const int MenuPositionZ = 36;

    private const int RowName = 0;
    private const int RowModel = 4;
    private const int RowType = 8;
    private const int RowClipLists = 40;

    /// <summary>Tests whether a record of one table starts at an offset.</summary>
    private delegate bool RecordTest(ReadOnlySpan<byte> shell, int offset);

    /// <summary>Reads the main-menu table.</summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <returns>The records in table order, or none when the file holds no such table or two.</returns>
    internal static IReadOnlyList<PsxSpiderManMenuRecord> ReadMenuRecords(ReadOnlySpan<byte> shell)
    {
        if (FindTable(shell, MenuRecordBytes, IsMenuRecord) is not { } table)
        {
            return [];
        }

        var (start, count) = table;
        var records = new PsxSpiderManMenuRecord[count];
        for (var index = 0; index < count; index++)
        {
            var offset = start + index * MenuRecordBytes;
            records[index] = new PsxSpiderManMenuRecord(
                index,
                ReadName(shell, Int32(shell, offset + MenuLabel)),
                Int32(shell, offset + MenuId),
                ReadName(shell, Int32(shell, offset + MenuFile)),
                Int32(shell, offset + MenuModel),
                Int32(shell, offset + MenuAngleX),
                Int32(shell, offset + MenuAngleZ),
                Int32(shell, offset + MenuPositionY),
                Int32(shell, offset + MenuPositionZ));
        }

        return records;
    }

    /// <summary>Reads the character-viewer table.</summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <returns>The rows in table order, or none when the file holds no such table or two.</returns>
    internal static IReadOnlyList<PsxSpiderManViewerRow> ReadViewerRows(ReadOnlySpan<byte> shell)
    {
        if (FindTable(shell, ViewerRowBytes, IsViewerRow) is not { } table)
        {
            return [];
        }

        var (start, count) = table;
        var rows = new PsxSpiderManViewerRow[count];
        for (var index = 0; index < count; index++)
        {
            var offset = start + index * ViewerRowBytes;
            var lists = new IReadOnlyList<int>?[ClipListCount];
            for (var list = 0; list < ClipListCount; list++)
            {
                lists[list] = ReadClipList(shell, Int32(shell, offset + RowClipLists + list * 4));
            }

            rows[index] = new PsxSpiderManViewerRow(
                index,
                ReadName(shell, Int32(shell, offset + RowName)),
                ReadName(shell, Int32(shell, offset + RowModel)),
                Int32(shell, offset + RowType),
                lists);
        }

        return rows;
    }

    /// <summary>Finds the one run of at least <see cref="MinimumRecords" /> records in a row.</summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <param name="stride">The record size.</param>
    /// <param name="isRecord">The test for one record.</param>
    /// <returns>The first record's offset and the record count, or null when there is no such run or more than one.</returns>
    private static (int Start, int Count)? FindTable(ReadOnlySpan<byte> shell, int stride, RecordTest isRecord)
    {
        (int Start, int Count)? table = null;
        var tables = 0;
        for (var start = 0; start + stride <= shell.Length; start += 4)
        {
            // A run starts where the record before it is not one.
            if (!isRecord(shell, start) || (start >= stride && isRecord(shell, start - stride)))
            {
                continue;
            }

            var count = 1;
            while (isRecord(shell, start + count * stride))
            {
                count++;
            }

            if (count >= MinimumRecords)
            {
                tables++;
                table = (start, count);
            }
        }

        return tables == 1 ? table : null;
    }

    private static bool IsMenuRecord(ReadOnlySpan<byte> shell, int offset) =>
        offset + MenuRecordBytes <= shell.Length &&
        IsName(shell, Int32(shell, offset + MenuLabel)) &&
        IsName(shell, Int32(shell, offset + MenuFile)) &&
        IsInt16(Int32(shell, offset + MenuId)) &&
        IsInt16(Int32(shell, offset + MenuModel));

    private static bool IsViewerRow(ReadOnlySpan<byte> shell, int offset)
    {
        if (offset + ViewerRowBytes > shell.Length ||
            !IsName(shell, Int32(shell, offset + RowName)) ||
            !IsName(shell, Int32(shell, offset + RowModel)) ||
            Int32(shell, offset + RowType) is < 0 or > MaximumType)
        {
            return false;
        }

        for (var list = 0; list < ClipListCount; list++)
        {
            var pointer = Int32(shell, offset + RowClipLists + list * 4);
            if (pointer != 0 && CountClips(shell, pointer) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsInt16(int value) => value == (short)value;

    /// <summary>Measures the name a pointer points to.</summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <param name="pointer">An offset in the file.</param>
    /// <returns>The name's length, or -1 when the pointer is not a name.</returns>
    private static int MeasureName(ReadOnlySpan<byte> shell, int pointer)
    {
        if (pointer <= 0 || pointer % 4 != 0 || pointer >= shell.Length)
        {
            return -1;
        }

        var text = shell[pointer..];
        var length = text[..Math.Min(text.Length, MaximumNameLength + 1)].IndexOf((byte)0);
        if (length <= 0)
        {
            return -1;
        }

        foreach (var character in text[..length])
        {
            if (character is < 0x20 or > 0x7E)
            {
                return -1;
            }
        }

        return length;
    }

    private static bool IsName(ReadOnlySpan<byte> shell, int pointer) => MeasureName(shell, pointer) > 0;

    private static string ReadName(ReadOnlySpan<byte> shell, int pointer) =>
        Encoding.ASCII.GetString(shell.Slice(pointer, MeasureName(shell, pointer)));

    /// <summary>Counts the clips of a list before its end marker.</summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <param name="pointer">A non-null list pointer.</param>
    /// <returns>The clip count, or -1 when the pointer is not a list inside the file.</returns>
    private static int CountClips(ReadOnlySpan<byte> shell, int pointer)
    {
        if (pointer <= 0 || pointer % 2 != 0)
        {
            return -1;
        }

        for (var clip = 0; clip <= MaximumClipsPerList; clip++)
        {
            var offset = pointer + clip * 2;
            if (offset + 2 > shell.Length)
            {
                return -1;
            }

            if (BinaryPrimitives.ReadUInt16LittleEndian(shell[offset..]) == ClipListEnd)
            {
                return clip;
            }
        }

        return -1;
    }

    private static IReadOnlyList<int>? ReadClipList(ReadOnlySpan<byte> shell, int pointer)
    {
        if (pointer == 0)
        {
            return null;
        }

        var clips = new int[CountClips(shell, pointer)];
        for (var clip = 0; clip < clips.Length; clip++)
        {
            clips[clip] = BinaryPrimitives.ReadUInt16LittleEndian(shell[(pointer + clip * 2)..]);
        }

        return clips;
    }

    private static int Int32(ReadOnlySpan<byte> shell, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(shell[offset..]);
}
