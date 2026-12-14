// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>The floor pieces the park editor fills a park's open ground with, by slot.</summary>
/// <param name="Single">The 1-by-1 floor piece of each of the five slots.</param>
/// <param name="Double">The 1-by-2 floor piece of each slot.</param>
/// <param name="Quad">The 2-by-2 floor piece of each slot.</param>
/// <remarks>Each entry is a theme-zero model number; <see cref="ThpsParkFloorPieces.ForTheme" /> maps them to a theme.</remarks>
internal sealed record ThpsParkFloorSet(IReadOnlyList<int> Single, IReadOnlyList<int> Double, IReadOnlyList<int> Quad);

/// <summary>Reads the floor pieces from the code that chooses them.</summary>
/// <remarks>
///     The editor keeps no table of them: when a theme is chosen it asks for each one by its theme-zero model number,
///     one call per slot of each kind, and stores the answers (THPS2 edmod.bin 0x13328: 1-by-1 0x15 then 0x24 four
///     times, 1-by-2 0x17 then 0x2B, 2-by-2 0x76 then 0x2A). The called routine finds the first piece row whose
///     theme-zero model is the number and returns its model for the theme (0x13608). The numbers are read from the
///     <c>addiu $a0, $zero, n</c> before each call; a run of fifteen calls to one routine of the shape a, b x4, c, d
///     x4, e, f x4 with six different numbers is accepted only when exactly one exists.
/// </remarks>
internal static class ThpsParkFloorPieces
{
    private const int Slots = 5;
    private const int Kinds = 3;
    private const int RunLength = Slots * Kinds;
    private const int ArgumentWindow = 6;
    private const uint JalOpcode = 3;
    private const uint AddiuOpcode = 9;
    private const uint JrOpcode = 0;
    private const uint JrFunction = 8;
    private const int ArgumentRegister = 4;

    /// <summary>Reads the floor pieces from the editor overlay, or null unless exactly one run exists.</summary>
    internal static ThpsParkFloorSet? Read(ReadOnlySpan<byte> editor)
    {
        var calls = new List<(uint Target, int? Argument)>();
        for (var at = 0; at + 4 <= editor.Length; at += 4)
        {
            var word = BinaryPrimitives.ReadUInt32LittleEndian(editor[at..]);
            if (word >> 26 == JalOpcode)
            {
                calls.Add((word & 0x03FFFFFF, Argument(editor, at)));
            }
        }

        ThpsParkFloorSet? found = null;
        var runs = 0;
        for (var start = 0; start + RunLength <= calls.Count; start++)
        {
            if (Match(calls, start) is { } set)
            {
                found = set;
                runs++;
            }
        }

        return runs == 1 ? found : null;
    }

    /// <summary>Maps a floor set's theme-zero model numbers to a theme, as the editor's lookup does.</summary>
    /// <returns>The theme's models, or null when a number names no piece.</returns>
    internal static ThpsParkFloorSet? ForTheme(ThpsParkFloorSet set, ThpsParkCatalog catalog, int theme)
    {
        int? Map(int model) => catalog.Pieces.FirstOrDefault(piece => piece.ThemeModels[0] == model)?.ThemeModels[theme];

        var kinds = new[] { set.Single, set.Double, set.Quad }.Select(kind => kind.Select(Map).ToArray()).ToArray();
        if (kinds.Any(static kind => kind.Any(static model => model is null)))
        {
            return null;
        }

        return new ThpsParkFloorSet(
            [.. kinds[0].Select(static model => model!.Value)],
            [.. kinds[1].Select(static model => model!.Value)],
            [.. kinds[2].Select(static model => model!.Value)]);
    }

    private static ThpsParkFloorSet? Match(List<(uint Target, int? Argument)> calls, int start)
    {
        var target = calls[start].Target;
        var numbers = new int[RunLength];
        for (var i = 0; i < RunLength; i++)
        {
            if (calls[start + i].Target != target || calls[start + i].Argument is not { } number)
            {
                return null;
            }

            numbers[i] = number;
        }

        var kinds = new int[Kinds][];
        for (var kind = 0; kind < Kinds; kind++)
        {
            var slots = numbers.AsSpan(kind * Slots, Slots);
            if (slots[1..].ContainsAnyExcept(slots[1]))
            {
                return null;
            }

            kinds[kind] = slots.ToArray();
        }

        var distinct = kinds.SelectMany(static kind => kind[..2]).Distinct().Count();
        return distinct == Kinds * 2 ? new ThpsParkFloorSet(kinds[0], kinds[1], kinds[2]) : null;
    }

    // The value the call's first argument register holds: set by an addiu from $zero in the call's delay slot or
    // within a few words before the call, not across another call or return. Any other write gives no value.
    private static int? Argument(ReadOnlySpan<byte> code, int call)
    {
        if (call + 8 <= code.Length && Writes(BinaryPrimitives.ReadUInt32LittleEndian(code[(call + 4)..]), out var delay))
        {
            return delay;
        }

        for (var back = 1; back <= ArgumentWindow && call - (back * 4) >= 0; back++)
        {
            var word = BinaryPrimitives.ReadUInt32LittleEndian(code[(call - (back * 4))..]);
            var opcode = word >> 26;
            if (opcode == JalOpcode || (opcode == JrOpcode && (word & 0x3F) == JrFunction))
            {
                return null;
            }

            if (Writes(word, out var value))
            {
                return value;
            }
        }

        return null;
    }

    // Whether an instruction writes the first argument register; the value is set when it is an addiu from $zero.
    private static bool Writes(uint word, out int? value)
    {
        value = null;
        var opcode = word >> 26;
        if (opcode == 0)
        {
            return ((word >> 11) & 0x1F) == ArgumentRegister;
        }

        if (opcode is not (>= 8 and <= 15 or >= 0x20 and <= 0x26) || ((word >> 16) & 0x1F) != ArgumentRegister)
        {
            return false;
        }

        if (opcode == AddiuOpcode && ((word >> 21) & 0x1F) == 0)
        {
            value = (short)(word & 0xFFFF);
        }

        return true;
    }
}
