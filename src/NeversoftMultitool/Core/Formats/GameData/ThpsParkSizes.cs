// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>The park editor's grid sizes, read from a PlayStation executable.</summary>
/// <remarks>
///     The retail editors look a park's size class up in five {u32 width, u32 height} rows of the main executable
///     (SLUS_010.66 0x800BEAE8, addressed by the editor overlay edmod.bin from 0xC6C on), and THPS3, THPS4 and THPS2's
///     May 2000 demo keep the same table. A candidate is exactly five consecutive pairs, each side 4 to 64 cells and
///     each grid 100 to 1024 cells, all five areas different, with no such pair before or after them; the shape alone
///     also matches an unrelated run of even numbers, so a candidate counts only when the editor's code forms its
///     address with a <c>lui</c> and a load or addition, and the table is accepted only when one candidate does. The
///     March 2000 prototype has none: its editor saves a fixed 24 by 24 grid.
/// </remarks>
internal static class ThpsParkSizes
{
    private const int Classes = 5;
    private const int Row = 8;
    private const int MinimumSide = 4;
    private const int MaximumSide = 64;
    private const int MinimumArea = 100;
    private const int MaximumArea = 1024;
    private const int ImageOffset = 0x800;
    private const int LoadAddressOffset = 0x18;
    private const int LuiSearchWords = 8;

    /// <summary>Reads the sizes by size class, or none unless exactly one table is addressed by the editor.</summary>
    /// <param name="executable">The whole PS-X EXE file.</param>
    /// <param name="editor">The editor's code: the overlay edmod.bin.</param>
    internal static IReadOnlyList<(int Width, int Height)> Read(ReadOnlySpan<byte> executable, ReadOnlySpan<byte> editor)
    {
        if (executable.Length <= ImageOffset)
        {
            return [];
        }

        var loadAddress = BinaryPrimitives.ReadUInt32LittleEndian(executable[LoadAddressOffset..]);
        (int Width, int Height)[]? found = null;
        for (var start = ImageOffset; start + (Classes * Row) <= executable.Length; start += 4)
        {
            if (IsRow(executable, start - Row) || IsRow(executable, start + (Classes * Row)))
            {
                continue;
            }

            var sizes = new (int Width, int Height)[Classes];
            var areas = new HashSet<int>();
            var valid = true;
            for (var i = 0; i < Classes && valid; i++)
            {
                var at = start + (i * Row);
                valid = IsRow(executable, at);
                if (valid)
                {
                    sizes[i] = Size(executable, at);
                    valid = areas.Add(sizes[i].Width * sizes[i].Height);
                }
            }

            if (!valid || !IsAddressed(editor, unchecked(loadAddress + (uint)(start - ImageOffset))))
            {
                continue;
            }

            if (found is not null)
            {
                return [];
            }

            found = sizes;
        }

        return found ?? [];
    }

    private static bool IsAddressed(ReadOnlySpan<byte> code, uint address)
    {
        var words = code.Length / 4;
        for (var word = 0; word < words; word++)
        {
            var access = Word(code, word);
            var opcode = access >> 26;
            if (opcode is not (PsxMipsCode.AddiuOpcode or (>= 0x20 and <= 0x25)) ||
                (ushort)access != (ushort)address)
            {
                continue;
            }

            var baseRegister = PsxMipsCode.Field(access, 21);
            for (var earlier = word - 1; earlier >= Math.Max(0, word - LuiSearchWords); earlier--)
            {
                var instruction = Word(code, earlier);
                if (PsxMipsCode.IsLui(instruction, baseRegister))
                {
                    if (PsxMipsCode.UpperAddress(instruction, access) == address)
                    {
                        return true;
                    }

                    break;
                }

                if (PsxMipsCode.Writes(instruction, baseRegister))
                {
                    break;
                }
            }
        }

        return false;
    }

    private static uint Word(ReadOnlySpan<byte> code, int word) =>
        BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(word * 4, 4));

    private static bool IsRow(ReadOnlySpan<byte> data, int at)
    {
        if (at < 0 || at + Row > data.Length)
        {
            return false;
        }

        var (width, height) = Size(data, at);
        return width is >= MinimumSide and <= MaximumSide && height is >= MinimumSide and <= MaximumSide &&
               width * height is >= MinimumArea and <= MaximumArea;
    }

    private static (int Width, int Height) Size(ReadOnlySpan<byte> data, int at) =>
        ((int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[at..]), int.MaxValue),
            (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 4)..]), int.MaxValue));
}
