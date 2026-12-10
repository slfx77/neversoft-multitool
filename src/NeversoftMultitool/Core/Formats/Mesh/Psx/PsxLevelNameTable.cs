// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Finds a PlayStation level table by the shape of its rows instead of a fixed executable offset.</summary>
/// <remarks>
///     Spider-Man's level search (the routine at 0x80018800 in SLUS_008.75) and THPS2's <c>Front_FindLevel</c> both
///     walk the table from its first row, stop at the first row whose trigger name is empty, give up after 41 rows,
///     and return the first row whose trigger matches. So a table here is a run of at most 41 rows whose name and
///     trigger pointers land on printable strings, the trigger being a <c>&lt;stem&gt;_t</c> file name, closed by a row
///     whose trigger is the empty string. Repeated triggers are kept; the first row wins when a file is matched.
///     An image is accepted only when exactly one such run exists in it.
/// </remarks>
internal static class PsxLevelNameTable
{
    private const uint LoadAddress = 0x80010000;
    private const int ImageOffset = 0x800;
    private const int MaximumRows = 41;
    private const int MinimumRows = 4;
    private const int MaximumStride = 0x400;

    /// <summary>The row shape of one family of level tables.</summary>
    /// <param name="TriggerOffset">The offset of the trigger-name pointer inside a row; the name pointer is at 0.</param>
    /// <param name="Stride">The row size, or null when it is taken from the distance between two trigger names.</param>
    /// <param name="RowBytes">The bytes of a row that are checked, which is also the smallest row size accepted.</param>
    /// <param name="GeometrySuffix">Appended to the trigger stem to name the level geometry.</param>
    /// <param name="SkaterLevel">True for THPS's SLevel lead fields, false for Spider-Man's flag words.</param>
    private sealed record Layout(int TriggerOffset, int? Stride, int RowBytes, string GeometrySuffix, bool SkaterLevel);

    // Spider-Man and Spider-Man 2: Enter Electro: { char* Name; char* TrgName; three flag words }.
    // The trigger l1a1_t loads l1a1_g.psx.
    private static readonly Layout SpiderMan = new(4, 0x14, 0x14, "_g.psx", false);

    // THPS SLevel lead fields: { pLevelName; pCityName; pVab; bool isCompetition; bool isLocked; pTRGName; ... },
    // bool being a word here. The row size differs between builds (0x78 in THPS1, 0x74 in the 2000 THPS2 prototypes,
    // 0x164 in the May 2000 THPS2 demo, 0x174 in retail THPS2 and THPS3), so it is measured. SkMar_T loads skmar.psx.
    private static readonly Layout SkaterLevel = new(0x14, null, 0x18, ".psx", true);

    private static readonly Layout[] Layouts = [SpiderMan, SkaterLevel];

    /// <summary>Reads the single level table of an executable image.</summary>
    /// <param name="image">A PS-X EXE trimmed to its declared image, as <see cref="ThpsPsxLevelCatalog.Image" /> gives it.</param>
    /// <param name="includeSkaterDetails">Whether to read the verified lead fields of a Tony Hawk row.</param>
    /// <returns>The table's rows in order, or none when no table or more than one table is found.</returns>
    internal static IReadOnlyList<PsxLevelName> Read(ReadOnlySpan<byte> image, bool includeSkaterDetails = false)
    {
        var triggers = TriggerFields(image);
        var tables = new List<PsxLevelName[]>();
        foreach (var layout in Layouts)
        {
            AddTables(image, layout, triggers, tables, includeSkaterDetails && layout.SkaterLevel);
        }
        return tables.Count == 1 ? tables[0] : [];
    }

    /// <summary>Lists every word-aligned image field that points at a trigger file name.</summary>
    private static List<int> TriggerFields(ReadOnlySpan<byte> image)
    {
        var fields = new List<int>();
        for (var field = ImageOffset; field <= image.Length - 4; field += 4)
        {
            if (IsTrigger(ThpsPsxLevelCatalog.Text(image, field)))
            {
                fields.Add(field);
            }
        }
        return fields;
    }

    /// <summary>Adds each complete run of rows that starts at one of the trigger fields.</summary>
    private static void AddTables(ReadOnlySpan<byte> image, Layout layout, List<int> triggers, List<PsxLevelName[]> tables,
        bool includeSkaterDetails)
    {
        for (var i = 0; i < triggers.Count; i++)
        {
            var stride = layout.Stride ?? (i + 1 < triggers.Count ? triggers[i + 1] - triggers[i] : 0);
            if (stride < layout.RowBytes || stride > MaximumStride)
            {
                continue;
            }
            var start = triggers[i] - layout.TriggerOffset;
            // A row that continues an earlier row is not the start of a table.
            if (IsRow(image, layout, start - stride))
            {
                continue;
            }
            var count = 0;
            while (count < MaximumRows && IsRow(image, layout, start + count * stride))
            {
                count++;
            }
            if (count >= MinimumRows && EndsTable(image, layout, start + count * stride))
            {
                tables.Add(Rows(image, layout, start, stride, count, includeSkaterDetails));
            }
        }
    }

    private static bool IsRow(ReadOnlySpan<byte> image, Layout layout, int row)
    {
        if (row < ImageOffset || row > image.Length - layout.RowBytes || ThpsPsxLevelCatalog.Text(image, row) is null ||
            !IsTrigger(ThpsPsxLevelCatalog.Text(image, row + layout.TriggerOffset)))
        {
            return false;
        }
        if (layout.SkaterLevel)
        {
            // The city may be empty (THPS3's last park); the two flags are 4-byte bools.
            return ThpsPsxLevelCatalog.Text(image, row + 4, allowEmpty: true) is not null &&
                   ThpsPsxLevelCatalog.Word(image, row + 0xC) <= 1 && ThpsPsxLevelCatalog.Word(image, row + 0x10) <= 1;
        }
        // The three trailing words are flag masks, never addresses.
        return !IsAddress(image, row + 8) && !IsAddress(image, row + 0xC) && !IsAddress(image, row + 0x10);
    }

    /// <summary>The closing row: its trigger pointer is valid and addresses an empty string.</summary>
    private static bool EndsTable(ReadOnlySpan<byte> image, Layout layout, int row)
    {
        var field = row + layout.TriggerOffset;
        return field >= ImageOffset && field <= image.Length - 4 &&
               ThpsPsxLevelCatalog.Text(image, field, allowEmpty: true) is { Length: 0 };
    }

    private static PsxLevelName[] Rows(ReadOnlySpan<byte> image, Layout layout, int start, int stride, int count,
        bool includeSkaterDetails)
    {
        var rows = new PsxLevelName[count];
        for (var i = 0; i < count; i++)
        {
            var row = start + i * stride;
            var trigger = ThpsPsxLevelCatalog.Text(image, row + layout.TriggerOffset)!;
            rows[i] = new PsxLevelName(i, ThpsPsxLevelCatalog.Text(image, row)!,
                trigger[..^2].ToLowerInvariant() + layout.GeometrySuffix)
            {
                SkaterDetails = includeSkaterDetails
                    ? ThpsPsxLevelCatalog.ReadSkaterDetails(image, row,
                        ThpsPsxLevelCatalog.Text(image, row + 4, allowEmpty: true)!, trigger.ToLowerInvariant() + ".trg")
                    : null
            };
        }
        return rows;
    }

    private static bool IsAddress(ReadOnlySpan<byte> image, int field)
    {
        var word = ThpsPsxLevelCatalog.Word(image, field);
        return word >= LoadAddress && word - LoadAddress < image.Length - ImageOffset;
    }

    /// <summary>A trigger file name: one to eight letters or digits, then <c>_t</c> in either case.</summary>
    private static bool IsTrigger(string? text) =>
        text is { Length: >= 3 and <= 10 } && text.EndsWith("_t", StringComparison.OrdinalIgnoreCase) &&
        text[..^2].All(char.IsAsciiLetterOrDigit);
}
