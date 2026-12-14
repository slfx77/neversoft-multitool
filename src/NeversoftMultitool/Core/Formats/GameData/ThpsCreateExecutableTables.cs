// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One of the 36 colour choices: a target hue in degrees and saturation and value factors (0x80 = 1).</summary>
internal sealed record ThpsCreateHue(int Hue, int Saturation, int Value);

/// <summary>The Create-A-Skater tables THPS2's executable holds, each found by its row shape.</summary>
/// <remarks>
///     <para>
///         Hues: 36 rows of three s32 {hue 0..359, saturation 0..255, value 1..255} with at least eight distinct hues
///         (SLUS_010.66 0x800C0C58, read by 0x8007161C, which treats choice 0 as "no change").
///     </para>
///     <para>
///         Base-hue overrides: 20-byte rows {char name[16], s32 hue} of BMP names, ended by a row starting with NUL
///         (0x800C0E64, read by 0x80073964): a shirt, sleeve or trouser texture listed here shifts from this hue
///         instead of its palette's average.
///     </para>
///     <para>
///         Weights: three consecutive tables of 20 s16 percentages, one per build mode (0x800B5C0C, 0x800B5C34 and
///         0x800B5C5C, chosen by 0x800110F0 from its mode argument): the ordinary one within 0..100 with the board and
///         wheels at 0, the child one within 0..1000, and the third zero except the head.
///     </para>
///     <para>Each table is accepted only when exactly one run of its shape exists in the file.</para>
/// </remarks>
internal sealed record ThpsCreateExecutableTables(
    IReadOnlyList<ThpsCreateHue> Hues,
    IReadOnlyDictionary<string, int> BaseHueOverrides,
    IReadOnlyList<IReadOnlyList<short>> WeightTables)
{
    internal const int HueCount = 36;
    private const int HueRow = 12;
    private const int OverrideRow = 20;
    private const int OverrideName = 16;
    private const int MinimumOverrides = 4;
    private const int WeightEntries = 20;
    private const int BuildModes = 3;
    private const int MinimumDistinctHues = 8;

    /// <summary>Reads the tables, or returns null unless each shape occurs exactly once.</summary>
    internal static ThpsCreateExecutableTables? Read(ReadOnlySpan<byte> executable)
    {
        var hues = FindHues(executable);
        var overrides = FindOverrides(executable);
        var weights = FindWeights(executable);
        return hues is null || overrides is null || weights is null ? null : new ThpsCreateExecutableTables(hues, overrides, weights);
    }

    private static ThpsCreateHue[]? FindHues(ReadOnlySpan<byte> data)
    {
        ThpsCreateHue[]? found = null;
        for (var start = 0; start <= data.Length - (HueCount * HueRow); start += 4)
        {
            if ((start >= HueRow && IsHue(data, start - HueRow)) || !IsHue(data, start))
            {
                continue;
            }

            var rows = 0;
            while (start + ((rows + 1) * HueRow) <= data.Length && IsHue(data, start + (rows * HueRow)))
            {
                rows++;
            }

            if (rows != HueCount)
            {
                continue;
            }

            var table = new ThpsCreateHue[HueCount];
            for (var i = 0; i < table.Length; i++)
            {
                var row = data[(start + (i * HueRow))..];
                table[i] = new ThpsCreateHue(BinaryPrimitives.ReadInt32LittleEndian(row),
                    BinaryPrimitives.ReadInt32LittleEndian(row[4..]), BinaryPrimitives.ReadInt32LittleEndian(row[8..]));
            }

            if (table.Select(static row => row.Hue).Distinct().Count() < MinimumDistinctHues)
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = table;
        }

        return found;
    }

    private static bool IsHue(ReadOnlySpan<byte> data, int offset)
    {
        var hue = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
        var saturation = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 4)..]);
        var value = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 8)..]);
        return hue is >= 0 and < 360 && saturation is >= 0 and <= 255 && value is >= 1 and <= 255;
    }

    private static Dictionary<string, int>? FindOverrides(ReadOnlySpan<byte> data)
    {
        Dictionary<string, int>? found = null;
        for (var start = 0; start <= data.Length - OverrideRow; start += 4)
        {
            if ((start >= OverrideRow && OverrideAt(data, start - OverrideRow) is not null) || OverrideAt(data, start) is null)
            {
                continue;
            }

            var rows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var end = start;
            while (OverrideAt(data, end) is { } row && rows.TryAdd(row.Name, row.Hue))
            {
                end += OverrideRow;
            }

            if (rows.Count < MinimumOverrides || end >= data.Length || data[end] != 0)
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = rows;
        }

        return found;
    }

    private static (string Name, int Hue)? OverrideAt(ReadOnlySpan<byte> data, int offset)
    {
        if (offset < 0 || offset > data.Length - OverrideRow)
        {
            return null;
        }

        var name = data.Slice(offset, OverrideName);
        var length = name.IndexOf((byte)0);
        var hue = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + OverrideName)..]);
        if (length < 5 || name[..length].ContainsAnyExceptInRange((byte)' ', (byte)'~') ||
            name[length..].ContainsAnyExcept((byte)0) || hue is < 0 or >= 360)
        {
            return null;
        }

        var text = Encoding.ASCII.GetString(name[..length]);
        return text.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) ? (text, hue) : null;
    }

    private static short[][]? FindWeights(ReadOnlySpan<byte> data)
    {
        short[][]? found = null;
        Span<short> tables = stackalloc short[WeightEntries * BuildModes];
        for (var start = 0; start <= data.Length - (tables.Length * 2); start += 2)
        {
            for (var i = 0; i < tables.Length; i++)
            {
                tables[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(start + (i * 2))..]);
            }

            var ordinary = tables[..WeightEntries];
            var child = tables.Slice(WeightEntries, WeightEntries);
            var head = tables[(WeightEntries * 2)..];
            if (ordinary.ContainsAnyExceptInRange((short)0, (short)100) || !ordinary.Contains((short)100) ||
                ordinary[16..].ContainsAnyExcept((short)0) || child.ContainsAnyExceptInRange((short)0, (short)1000) ||
                head[ThpsCreateSourceParts.Head] <= 0 || head[..ThpsCreateSourceParts.Head].ContainsAnyExcept((short)0) ||
                head[(ThpsCreateSourceParts.Head + 1)..].ContainsAnyExcept((short)0))
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = [ordinary.ToArray(), child.ToArray(), head.ToArray()];
        }

        return found;
    }
}
