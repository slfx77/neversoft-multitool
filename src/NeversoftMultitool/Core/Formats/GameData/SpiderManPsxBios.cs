// SPDX-License-Identifier: 0BSD

using System.Text;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Reads every sheet of the Spider-Man and Spider-Man 2 character viewer's charbio.dat.</summary>
/// <remarks>
///     <para>
///         The file is a run of sections, each 0x01 then its name, then lines of NUL-terminated printable text,
///         each line optionally preceded by style records (0x02 and three bytes); 0xFF ends the file. In every
///         shipped copy (PS1, Dreamcast and Windows) a styled line is either a label ending in a colon or the first
///         line of the value that label introduces, and unstyled lines continue that value.
///     </para>
///     <para>
///         The character sheets come first; the costume sheets start at the section named "spider-man", as in
///         <see cref="Mesh.Psx.PsxSpiderManCharacterBio" />.
///     </para>
/// </remarks>
internal static class SpiderManPsxBios
{
    internal const string FileName = "charbio.dat";
    private const string FirstCostume = "spider-man";
    private const byte Section = 0x01;
    private const byte Style = 0x02;
    private const byte End = 0xFF;
    private const int StyleLength = 4;

    /// <summary>Reads every sheet.</summary>
    /// <param name="data">The whole charbio.dat file.</param>
    /// <returns>The sheets in file order; none when any part breaks the grammar.</returns>
    internal static IReadOnlyList<SpiderManPsxBio> Read(ReadOnlySpan<byte> data)
    {
        var sheets = new List<SpiderManPsxBio>();
        var position = 0;
        var costume = false;
        while (position < data.Length && data[position] == Section)
        {
            position++;
            if (Line(data, ref position) is not { } id)
            {
                return [];
            }

            costume |= id == FirstCostume;
            if (Fields(data, ref position) is not { Count: > 0 } fields)
            {
                return [];
            }

            sheets.Add(new SpiderManPsxBio(id, costume, fields));
        }

        return position == data.Length - 1 && data[position] == End ? sheets : [];
    }

    /// <summary>Reads one section's fields, up to the next section or the end mark.</summary>
    private static List<SpiderManPsxBioField>? Fields(ReadOnlySpan<byte> data, ref int position)
    {
        var fields = new List<SpiderManPsxBioField>();
        List<string>? lines = null;
        var labelled = false;
        while (position < data.Length && data[position] is not (Section or End))
        {
            var styled = false;
            while (position < data.Length && data[position] == Style)
            {
                if (data.Length - position < StyleLength)
                {
                    return null;
                }

                position += StyleLength;
                styled = true;
            }

            if (Line(data, ref position) is not { } text)
            {
                return null;
            }

            if (styled && text.EndsWith(':'))
            {
                lines = [];
                fields.Add(new SpiderManPsxBioField(text[..^1], lines));
                labelled = true;
                continue;
            }

            if (lines is null || (styled && !labelled))
            {
                return null;
            }

            lines.Add(text);
            labelled = false;
        }

        return fields.TrueForAll(static field => field.Lines.Count > 0) ? fields : null;
    }

    private static string? Line(ReadOnlySpan<byte> data, ref int position)
    {
        var remaining = data[position..];
        var length = remaining.IndexOf((byte)0);
        if (length <= 0 || remaining[..length].ContainsAnyExceptInRange((byte)' ', (byte)'~'))
        {
            return null;
        }

        position += length + 1;
        return Encoding.ASCII.GetString(remaining[..length]);
    }
}
