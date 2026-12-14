// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Reads the pre-made Create-A-Skaters from THPS2's editor overlay, creedit.bin.</summary>
/// <remarks>
///     <para>
///         The overlay (linked at 0) holds 128-byte records ending at one whose first byte is zero. Its loader at
///         0x9B88 copies a record into the editor's skater: name +0x00 and hometown +0x10 (16 bytes each), age
///         +0x20, weight +0x23, style +0x24, stance +0x25, the four colour bytes +0x27 to +0x2A, and seven part ids
///         +0x64. The menu rows fix the ranges: the age widget (0x3788) runs 5 to 55, style (0x3E40) steps through
///         0 to 2, stance (0x3ED0) through 0 and 1, and weight (0x3F5C) by 5 from 70 to 145 pounds. Style 0, 1 and
///         2 show the Vert, Street and All Around icons, and stance 0 and 1 the Regular and Goofy ones (0x4198);
///         0x2DBC indexes one table by either this style byte or a skater row's, so both share the skater rows'
///         numbering. The colour widgets built at 0x8668, 0x873C, 0x8798 and 0x8830 carry the Cap, Shirt, Sleeve
///         and Pants color labels, offer 36 hues each and write the same four bytes the loader copies. The loader
///         also copies the word at +0x54 into the skater builder's state (+0xC), which the builder (SLUS_010.66
///         0x800740E8) reads as its build mode: 0 ordinary, 1 child, 2 the head-only weights; only Connor Jewett and
///         Hudson hold 1. +0x26 and +0x58 are not read here; the remaining bytes are zero.
///     </para>
///     <para>
///         The game finds a part by id (SLUS_010.66 0x8006E6B0). cretex.bin's heads, shirts, lower bodies, socks
///         and shoes take ids in file order (lower geometries take none), and 0x8006F0EC then adds three heads in
///         code after the last shoe. The id slots are head, torso, logo, an unused slot (-1), legs, socks and
///         shoes; a logo is either the torso itself (none) or a logo shirt of that torso. A record is accepted only
///         when every slot names a part of its kind, so the copies of this table in THPS3's and THPS4's overlays,
///         whose part lists are different, read as nothing.
///     </para>
/// </remarks>
internal static class ThpsCreatePremades
{
    internal const string FileName = "creedit.bin";
    private const int RecordSize = 128;
    private const int MinimumRecords = 8;
    private const int TextLength = 16;
    private const int HueCount = 36;
    private const int CodeHeads = 3;
    private const int BuildModeOffset = 0x54;
    private const uint BuildModes = 3;

    /// <summary>Finds and reads the one table of pre-made skaters.</summary>
    /// <param name="overlay">The whole creedit.bin file.</param>
    /// <param name="parts">The build's cretex.bin part list.</param>
    /// <returns>The skaters in menu order; empty unless exactly one table fits the part list.</returns>
    internal static IReadOnlyList<ThpsCreatePremade> Read(ReadOnlySpan<byte> overlay, ThpsCreateParts parts)
    {
        List<ThpsCreatePremade>? found = null;
        for (var offset = 0; offset + RecordSize <= overlay.Length; offset += 4)
        {
            var run = new List<ThpsCreatePremade>();
            var end = offset;
            while (end + RecordSize <= overlay.Length && Record(overlay.Slice(end, RecordSize), parts) is { } skater)
            {
                run.Add(skater);
                end += RecordSize;
            }

            if (run.Count < MinimumRecords || (end < overlay.Length && overlay[end] != 0))
            {
                continue;
            }

            if (found is not null)
            {
                return [];
            }

            found = run;
            offset = end - 4;
        }

        return found ?? [];
    }

    private static ThpsCreatePremade? Record(ReadOnlySpan<byte> record, ThpsCreateParts parts)
    {
        var name = Text(record[..TextLength]);
        var hometown = Text(record.Slice(TextLength, TextLength));
        int age = record[0x20], weight = record[0x23], style = record[0x24], stance = record[0x25];
        var buildMode = BinaryPrimitives.ReadUInt32LittleEndian(record[BuildModeOffset..]);
        if (name is null || hometown is null || age is < 5 or > 55 || record[0x21] != 0 || record[0x22] != 0 ||
            buildMode >= BuildModes ||
            weight is < 70 or > 145 || style > 2 || stance > 1 || record.Slice(0x27, 4).ContainsAnyExceptInRange(
                (byte)0, (byte)(HueCount - 1)) || record[0x2B..0x54].ContainsAnyExcept((byte)0) ||
            record[0x5C..0x64].ContainsAnyExcept((byte)0))
        {
            return null;
        }

        Span<int> ids = stackalloc int[7];
        for (var slot = 0; slot < ids.Length; slot++)
        {
            ids[slot] = BinaryPrimitives.ReadInt32LittleEndian(record[(0x64 + (slot * 4))..]);
        }

        var heads = parts.Heads.Count;
        var shirts = heads + parts.UpperBodies.Count;
        var legs = shirts + parts.LowerBodies.Count;
        var socks = legs + parts.Socks.Count;
        var shoes = socks + parts.Shoes.Count;
        var torso = ids[1] - heads;
        var logo = ids[2] - heads;
        var headFits = (uint)ids[0] < (uint)heads || (uint)(ids[0] - shoes) < CodeHeads;
        if (!headFits || (uint)torso >= (uint)parts.UpperBodies.Count || parts.UpperBodies[torso].LogoOf is not null ||
            (logo != torso && ((uint)logo >= (uint)parts.UpperBodies.Count ||
                parts.UpperBodies[logo].LogoOf != torso)) || ids[3] != -1 ||
            (uint)(ids[4] - shirts) >= (uint)parts.LowerBodies.Count ||
            (uint)(ids[5] - legs) >= (uint)parts.Socks.Count || (uint)(ids[6] - socks) >= (uint)parts.Shoes.Count)
        {
            return null;
        }

        return new ThpsCreatePremade(name, hometown, age, (ThpsPsxSkaterStyle)style, (ThpsPsxSkaterStance)stance,
            weight, record[0x27], record[0x28], record[0x29], record[0x2A], ids[0] < heads ? ids[0] : null,
            ids[0] < heads ? null : ids[0] - shoes, torso, logo == torso ? null : logo, ids[4] - shirts, ids[5] - legs,
            ids[6] - socks, (int)buildMode);
    }

    /// <summary>A printable name of 1 to 15 characters, NUL-terminated and zero-filled; otherwise null.</summary>
    private static string? Text(ReadOnlySpan<byte> field)
    {
        var length = field.IndexOf((byte)0);
        return length < 1 || field[..length].ContainsAnyExceptInRange((byte)' ', (byte)'~') ||
            field[length..].ContainsAnyExcept((byte)0)
                ? null
                : Encoding.ASCII.GetString(field[..length]);
    }
}
