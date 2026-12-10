// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>A movie declared by the retail US THPS3 executable.</summary>
internal sealed record Thps3PsxMovie(int Index, string Path, string? Title, ushort Width, ushort Height, ushort EndFrame)
{
    internal bool PresentInSource { get; init; }
}

/// <summary>Reads the retail US PlayStation movie table, including declarations for absent disc files.</summary>
internal static class Thps3PsxMovies
{
    private const int TableOffset = 0xB2A30;
    private const int RowSize = 0x24;
    private const int RowCount = 31;

    internal static IReadOnlyList<Thps3PsxMovie> Read(ReadOnlySpan<byte> executable)
    {
        var image = ThpsPsxLevelCatalog.Image(executable);
        var end = TableOffset + RowSize * RowCount;
        if (image.Length < end + RowSize || image.Slice(end, RowSize).ContainsAnyExcept((byte)0) ||
            ThpsPsxLevelCatalog.Text(image, TableOffset) != @"\ACTIV.STR;1" ||
            ThpsPsxLevelCatalog.Text(image, end - RowSize) != @"\X\BAILS01.STR;1")
        {
            return [];
        }

        var rows = new Thps3PsxMovie[RowCount];
        for (var index = 0; index < rows.Length; index++)
        {
            var row = TableOffset + index * RowSize;
            var path = MoviePath(ThpsPsxLevelCatalog.Text(image, row));
            var title = ThpsPsxLevelCatalog.Word(image, row + 4) == 0 ? null : ThpsPsxLevelCatalog.Text(image, row + 4);
            var width = BinaryPrimitives.ReadUInt16LittleEndian(image[(row + 0xA)..]);
            var height = BinaryPrimitives.ReadUInt16LittleEndian(image[(row + 0xC)..]);
            var endFrame = BinaryPrimitives.ReadUInt16LittleEndian(image[(row + 0xE)..]);
            if (path is null || width is 0 or > 320 || height is 0 or > 240 || endFrame == 0 ||
                (title is null && ThpsPsxLevelCatalog.Word(image, row + 4) != 0))
            {
                return [];
            }
            rows[index] = new Thps3PsxMovie(index, path, title, width, height, endFrame);
        }
        return rows;
    }

    private static string? MoviePath(string? discPath)
    {
        if (discPath is not { Length: > 7 } || discPath[0] != '\\' ||
            !discPath.EndsWith(".STR;1", StringComparison.Ordinal) ||
            !discPath[1..^6].Split('\\').All(part => part.Length > 0 &&
                part.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')))
        {
            return null;
        }
        return discPath[1..^2].Replace('\\', '/');
    }
}
