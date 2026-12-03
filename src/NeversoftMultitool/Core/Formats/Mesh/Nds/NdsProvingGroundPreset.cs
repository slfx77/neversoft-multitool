// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>The three body slots and palette choices assigned by the fixed USA menu initializer.</summary>
internal sealed record NdsProvingGroundPreset(int SkinPalette, int[] Parts, int[] ComponentPalettes, int Deck)
{
    internal const int FirstInstruction = 0x86420;
    internal const int ProfileCount = 15;
    private const int EndInstruction = 0x867fc;
    private const int AppearanceTable = 0xae1ac;
    private const int FirstInitializer = 0x86a78;

    // The retail ARM9 initializer constructs the records at runtime. Decode its bounded
    // argument setup and require the matching record address, thunk and fixed class.
    internal static bool TryRead(ReadOnlySpan<byte> code, uint addressBase, int profile, ref int cursor,
        [NotNullWhen(true)] out NdsProvingGroundPreset? preset)
    {
        preset = null;
        if ((uint)profile >= ProfileCount || cursor < FirstInstruction || code.Length < EndInstruction)
        {
            return false;
        }

        Span<uint> registers = stackalloc uint[16];
        Span<uint> stack = stackalloc uint[7];
        registers.Fill(uint.MaxValue);
        stack.Fill(uint.MaxValue);
        while (cursor < EndInstruction)
        {
            var at = cursor;
            var word = Word(code, at);
            cursor += 4;
            var register = (int)((word >> 12) & 15);
            var operand = (int)(word & 0xfff);
            if ((word & 0xffff0f00) == 0xe3a00000)
            {
                registers[register] = word & 0xff;
            }
            else if ((word & 0xffff0ff0) == 0xe1a00000)
            {
                registers[register] = registers[(int)(word & 15)];
            }
            else if ((word & 0xffff0000) == 0xe58d0000 && operand % 4 == 0 && operand / 4 < stack.Length)
            {
                stack[operand / 4] = registers[register];
            }
            else if ((word & 0xfffff000) == 0xe59f0000 && at + 8 + operand <= code.Length - 4)
            {
                registers[0] = Word(code, at + 8 + operand);
            }
            else if ((word & 0xff000000) == 0xeb000000)
            {
                var target = at + 8 + (int)(word & 0xffffff) * 4;
                if (target != FirstInitializer + profile * 12 || registers[0] != addressBase + AppearanceTable + profile * 20L ||
                    registers[1] != 0 || registers[2] > 1 || registers[3] > 3 ||
                    stack[0] != 0xa8 + profile || stack[1] != 0xb7 + profile || stack[2] != 0xc6 + profile ||
                    stack[3] > 8 || stack[4] > 8 || stack[5] > 8 || stack[6] != profile + 1)
                {
                    return false;
                }

                preset = new((int)registers[3], [(int)stack[0], (int)stack[1], (int)stack[2]],
                    [(int)stack[3], (int)stack[4], (int)stack[5]], (int)stack[6]);
                return true;
            }
            else
            {
                return false;
            }
        }

        return false;
    }

    private static uint Word(ReadOnlySpan<byte> code, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(code[offset..]);
}
