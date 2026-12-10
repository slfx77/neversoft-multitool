// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Finds a PlayStation Tony Hawk's Pro Skater skater table by the shape of its rows.</summary>
/// <remarks>
///     <para>
///         Three layouts are known. THPS1 (SLUS_008.60) keeps the THPS2 prototype's lead fields, puts six profile
///         strings after the name and has no ability bytes. The March and June 2000 THPS2 prototypes use the
///         decompiled <c>SStats</c> (0x158 bytes). The May 2000 THPS2 demo drops the four stat words and moves the
///         name forward. Retail THPS2 (SLUS_010.66) and the PlayStation THPS3 (SLUS_014.19) and THPS4 (SLUS_014.85)
///         share a 0x154-byte row that opens with eight model names. THPS1's January 1999 prototype has a smaller row
///         of its own, which is not read.
///     </para>
///     <para>
///         A row is accepted when its name, model and deck pointers land on printable strings, its deck graphics and
///         portrait are bitmap names and its numbers are in range. A table is a run of at least eight such rows; an
///         executable is read only when exactly one run exists in it.
///     </para>
/// </remarks>
internal static class ThpsPsxSkaterTable
{
    private const uint LoadAddress = 0x80010000;
    private const int ImageOffset = 0x800;
    private const int DeckCount = 8;
    private const int DeckStride = 0x20;
    private const int MinimumRows = 8;
    private const int MaximumRows = 64;
    private const int MaximumBiographyLines = 32;
    private const int MaximumStat = 10;

    /// <param name="ModelCount">The model name slots at the start of the row.</param>
    /// <param name="NamedModels">The leading slots that always name a file; the others may be zero.</param>
    private sealed record Layout(ThpsPsxSkaterLayout Kind, int Stride, int ModelCount, int NamedModels, int NameOffset,
        int DeckOffset, bool DeckValues, int? ShortNameOffset = null, int? BarsOffset = null, int? ProfileOffset = null,
        int? AbilityOffset = null, int? PortraitOffset = null, int? BiographyOffset = null,
        int? AvailableOffset = null);

    // THPS1: PSXName, PSXName2, FrontName, ComboID, four bytes, Neck, the four bars and a fifth word, Name, six
    // profile strings, three checksums, then the decks. THPS1's deck routine at 0x80054924 compares the tapes byte at
    // deck +8 (row +0x5C) with the tapes collected.
    private static readonly Layout Thps1 = new(ThpsPsxSkaterLayout.Thps1, 0x154, 3, 3, 0x2C, 0x54, true,
        BarsOffset: 0x18, ProfileOffset: 0x30);

    // The decompiled SStats: the THPS1 lead without the profile, the decks at 0x3C, then Ability[12], PortraitName,
    // BioText and Available.
    private static readonly Layout Prototype = new(ThpsPsxSkaterLayout.Thps2Prototype, 0x158, 3, 3, 0x2C, 0x3C, true,
        BarsOffset: 0x18, AbilityOffset: 0x13C, PortraitOffset: 0x148, BiographyOffset: 0x14C, AvailableOffset: 0x150);

    // The May 2000 demo: four model names, ComboID, four bytes, Neck, a spare word, Name, three checksums, then the
    // prototype's decks, ability bytes, portrait, biography and availability, in a 0x154-byte row.
    private static readonly Layout Demo = new(ThpsPsxSkaterLayout.Thps2Demo, 0x154, 4, 4, 0x20, 0x30, true,
        AbilityOffset: 0x130, PortraitOffset: 0x13C, BiographyOffset: 0x140, AvailableOffset: 0x144);

    // Eight model names, the full and short names, the decks, twelve ability bytes, portrait, biography, availability.
    // The deck words after the two pointers are not read: their meaning in these builds is unproven.
    private static readonly Layout Retail = new(ThpsPsxSkaterLayout.Retail, 0x154, 8, 2, 0x20, 0x28, false,
        ShortNameOffset: 0x24, AbilityOffset: 0x128, PortraitOffset: 0x134, BiographyOffset: 0x138,
        AvailableOffset: 0x13C);

    private static readonly Layout[] Layouts = [Thps1, Prototype, Demo, Retail];

    /// <summary>Reads the single skater table of a PlayStation executable.</summary>
    /// <param name="executable">The whole PS-X EXE file.</param>
    /// <param name="layout">The layout of the table that was read.</param>
    /// <returns>The rows in table order, or none when no table or more than one table is found.</returns>
    internal static IReadOnlyList<ThpsPsxSkater> Read(ReadOnlySpan<byte> executable, out ThpsPsxSkaterLayout? layout)
    {
        layout = null;
        var image = ThpsPsxLevelCatalog.Image(executable);
        if (image.IsEmpty)
        {
            return [];
        }
        ThpsPsxSkater[]? found = null;
        var runs = 0;
        foreach (var candidate in Layouts)
        {
            for (var start = ImageOffset; start <= image.Length - candidate.Stride; start += 4)
            {
                if (!IsRow(image, candidate, start) || IsRow(image, candidate, start - candidate.Stride))
                {
                    continue;
                }
                var count = 1;
                while (count < MaximumRows && IsRow(image, candidate, start + count * candidate.Stride))
                {
                    count++;
                }
                if (count < MinimumRows)
                {
                    continue;
                }
                if (++runs > 1)
                {
                    layout = null;
                    return [];
                }
                found = Rows(image, candidate, start, count);
                layout = candidate.Kind;
            }
        }
        return found ?? [];
    }

    private static bool IsRow(ReadOnlySpan<byte> image, Layout layout, int row)
    {
        if (row < ImageOffset || row > image.Length - layout.Stride ||
            ThpsPsxLevelCatalog.Text(image, row + layout.NameOffset) is not { } name || IsBitmap(name))
        {
            return false;
        }
        for (var model = 0; model < layout.ModelCount; model++)
        {
            // The retail rows leave unused outfit slots zero; the first outfit's model and library are always named.
            var field = row + 4 * model;
            if (ThpsPsxLevelCatalog.Text(image, field) is null &&
                (model < layout.NamedModels || ThpsPsxLevelCatalog.Word(image, field) != 0))
            {
                return false;
            }
        }
        return Optional(image, row, layout.ShortNameOffset) && Bars(image, row, layout.BarsOffset) &&
               Profile(image, row, layout.ProfileOffset) && Decks(image, row, layout) &&
               Abilities(image, row, layout.AbilityOffset) && Portrait(image, row, layout.PortraitOffset) &&
               Biography(image, row, layout.BiographyOffset) is not null &&
               (layout.AvailableOffset is not { } available || ThpsPsxLevelCatalog.Word(image, row + available) <= 1);
    }

    private static bool Optional(ReadOnlySpan<byte> image, int row, int? offset) =>
        offset is not { } field || ThpsPsxLevelCatalog.Text(image, row + field) is not null;

    private static bool Bars(ReadOnlySpan<byte> image, int row, int? offset)
    {
        if (offset is not { } field)
        {
            return true;
        }
        for (var i = 0; i < 4; i++)
        {
            if (ThpsPsxLevelCatalog.Word(image, row + field + 4 * i) > MaximumStat)
            {
                return false;
            }
        }
        return true;
    }

    private static bool Profile(ReadOnlySpan<byte> image, int row, int? offset)
    {
        if (offset is not { } field)
        {
            return true;
        }
        for (var i = 0; i < 6; i++)
        {
            if (ThpsPsxLevelCatalog.Text(image, row + field + 4 * i) is null)
            {
                return false;
            }
        }
        return true;
    }

    private static bool Decks(ReadOnlySpan<byte> image, int row, Layout layout)
    {
        for (var deck = 0; deck < DeckCount; deck++)
        {
            var field = row + layout.DeckOffset + deck * DeckStride;
            if (ThpsPsxLevelCatalog.Text(image, field) is not { } graphic || !IsBitmap(graphic) ||
                ThpsPsxLevelCatalog.Text(image, field + 4) is null)
            {
                return false;
            }
            if (layout.DeckValues && (ThpsPsxLevelCatalog.Word(image, field + 8) > byte.MaxValue ||
                                      !Bars(image, field, 0xC)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool Abilities(ReadOnlySpan<byte> image, int row, int? offset)
    {
        if (offset is not { } field)
        {
            return true;
        }
        var bytes = image.Slice(row + field, 12);
        return !bytes[..10].ContainsAnyExceptInRange((byte)0, (byte)MaximumStat) && bytes[10] <= 2 && bytes[11] <= 1;
    }

    private static bool Portrait(ReadOnlySpan<byte> image, int row, int? offset) =>
        offset is not { } field || ThpsPsxLevelCatalog.Text(image, row + field) is { } portrait && IsBitmap(portrait);

    /// <summary>Reads the null-terminated array of line pointers a row's biography field addresses.</summary>
    /// <returns>
    ///     The lines, none for a zero pointer or a layout without the field, or null when the array is invalid.
    /// </returns>
    private static string[]? Biography(ReadOnlySpan<byte> image, int row, int? offset)
    {
        if (offset is not { } field)
        {
            return [];
        }
        var address = ThpsPsxLevelCatalog.Word(image, row + field);
        if (address == 0)
        {
            return [];
        }
        if (address < LoadAddress || address - LoadAddress > image.Length - ImageOffset - 4)
        {
            return null;
        }
        var lines = new List<string>();
        for (var entry = ImageOffset + (int)(address - LoadAddress); entry <= image.Length - 4; entry += 4)
        {
            if (ThpsPsxLevelCatalog.Word(image, entry) == 0)
            {
                return [.. lines];
            }
            var line = ThpsPsxLevelCatalog.Text(image, entry, allowEmpty: true);
            if (lines.Count == MaximumBiographyLines || line is null)
            {
                return null;
            }
            lines.Add(line);
        }
        return null;
    }

    private static ThpsPsxSkater[] Rows(ReadOnlySpan<byte> image, Layout layout, int start, int count)
    {
        var rows = new ThpsPsxSkater[count];
        for (var i = 0; i < count; i++)
        {
            var row = start + i * layout.Stride;
            var models = new List<string>(layout.ModelCount);
            for (var model = 0; model < layout.ModelCount; model++)
            {
                if (ThpsPsxLevelCatalog.Text(image, row + 4 * model) is { } stem)
                {
                    models.Add(stem);
                }
            }
            var abilities = layout.AbilityOffset is { } ability ? image.Slice(row + ability, 12) : [];
            rows[i] = new ThpsPsxSkater
            {
                Index = i,
                Name = ThpsPsxLevelCatalog.Text(image, row + layout.NameOffset)!,
                ShortName = layout.ShortNameOffset is { } shortName
                    ? ThpsPsxLevelCatalog.Text(image, row + shortName) : null,
                Models = models,
                Bars = layout.BarsOffset is { } bars ? ReadBars(image, row + bars) : null,
                Profile = layout.ProfileOffset is { } profile ? ReadProfile(image, row + profile) : null,
                Abilities = abilities.IsEmpty ? [] : [.. abilities[..10].ToArray().Select(value => (int)value)],
                Style = abilities.IsEmpty ? null : (ThpsPsxSkaterStyle)abilities[10],
                Stance = abilities.IsEmpty ? null : (ThpsPsxSkaterStance)abilities[11],
                Decks = ReadDecks(image, row + layout.DeckOffset, layout.DeckValues),
                Portrait = layout.PortraitOffset is { } portrait
                    ? ThpsPsxLevelCatalog.Text(image, row + portrait) : null,
                Biography = Biography(image, row, layout.BiographyOffset) ?? [],
                AvailableAtStart = layout.AvailableOffset is { } available
                    ? ThpsPsxLevelCatalog.Word(image, row + available) != 0 : null
            };
        }
        return rows;
    }

    private static ThpsPsxSkaterBars ReadBars(ReadOnlySpan<byte> image, int field) =>
        new((int)ThpsPsxLevelCatalog.Word(image, field), (int)ThpsPsxLevelCatalog.Word(image, field + 4),
            (int)ThpsPsxLevelCatalog.Word(image, field + 8), (int)ThpsPsxLevelCatalog.Word(image, field + 12));

    private static ThpsPsxSkaterProfile ReadProfile(ReadOnlySpan<byte> image, int field)
    {
        var lines = new string[6];
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = ThpsPsxLevelCatalog.Text(image, field + 4 * i)!;
        }
        return new ThpsPsxSkaterProfile(lines[0], lines[1], lines[2], lines[3], lines[4], lines[5]);
    }

    private static ThpsPsxSkaterDeck[] ReadDecks(ReadOnlySpan<byte> image, int first, bool values)
    {
        var decks = new ThpsPsxSkaterDeck[DeckCount];
        for (var deck = 0; deck < decks.Length; deck++)
        {
            var field = first + deck * DeckStride;
            decks[deck] = new ThpsPsxSkaterDeck(ThpsPsxLevelCatalog.Text(image, field + 4)!,
                ThpsPsxLevelCatalog.Text(image, field)!,
                values ? image[field + 8] : null,
                values ? ReadBars(image, field + 0xC) : null);
        }
        return decks;
    }

    /// <summary>A bitmap file name: at most twelve letters, digits and underscores ending in <c>.bmp</c>.</summary>
    private static bool IsBitmap(string text) =>
        text.Length is >= 5 and <= 12 && text.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase) &&
        text[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
