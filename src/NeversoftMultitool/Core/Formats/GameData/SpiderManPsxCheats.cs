// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>
///     Reads the cheat words of Spider-Man and Spider-Man 2: Enter Electro from their PlayStation executables.
/// </summary>
/// <remarks>
///     <para>
///         A row is two pointers, the code and the effect text. The cheat screen's lookup walks the rows in steps of
///         eight bytes, compares the typed word with each code and stops at a count it states: 31 in the 2000-6-12
///         prototype (0x80072084), 23 in SLUS_008.75 (0x8006F7EC) and 10 in Spider-Man 2 (SLES_036.23 0x8007AC50).
///         The front end's shell.bin reads the effect at +4 (final 0x14774).
///     </para>
///     <para>
///         The table is found by shape: eight or more rows in a row whose codes are three to nine capitals, digits or
///         spaces and whose effects are printable text, at least one of them with a lowercase letter. The THPS
///         games' high-score initials have the same two-pointer shape but no lowercase text, and the 2000-4-29
///         prototype lists codes without effects; neither is read.
///     </para>
/// </remarks>
internal static class SpiderManPsxCheats
{
    private const int RowStride = 8;
    private const int MinimumRows = 8;
    private const int ImageOffset = 0x800;

    /// <summary>Reads the cheat table.</summary>
    /// <param name="executable">The whole PS-X EXE file.</param>
    /// <returns>The rows in table order; none when the executable holds no such table or more than one.</returns>
    internal static IReadOnlyList<SpiderManPsxCheat> Read(ReadOnlySpan<byte> executable)
    {
        var image = ThpsPsxLevelCatalog.Image(executable);
        IReadOnlyList<SpiderManPsxCheat>? found = null;
        var offset = ImageOffset;
        while (offset <= image.Length - RowStride)
        {
            if (ReadRow(image, offset, 0) is null)
            {
                offset += 4;
                continue;
            }

            var rows = new List<SpiderManPsxCheat>();
            while (offset <= image.Length - RowStride && ReadRow(image, offset, rows.Count) is { } row)
            {
                rows.Add(row);
                offset += RowStride;
            }

            if (rows.Count < MinimumRows || !rows.Exists(row => row.Effect.Any(char.IsAsciiLetterLower)))
            {
                continue;
            }

            if (found is not null)
            {
                return [];
            }

            found = rows;
        }

        return found ?? [];
    }

    private static SpiderManPsxCheat? ReadRow(ReadOnlySpan<byte> image, int offset, int index) =>
        ThpsPsxLevelCatalog.Text(image, offset) is { } code && IsCode(code) &&
        ThpsPsxLevelCatalog.Text(image, offset + 4, allowEmpty: true) is { } effect
            ? new SpiderManPsxCheat(index, code, effect)
            : null;

    private static bool IsCode(string code) =>
        code.Length is >= 3 and <= 9 && (char.IsAsciiLetterUpper(code[0]) || char.IsAsciiDigit(code[0])) &&
        code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == ' ');
}
