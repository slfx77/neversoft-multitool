// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The code of one PS-X EXE image as R3000 words, with the address it is loaded at and the value its code gives
///     gp, so that the surface-effect readers can follow loads and stores to the globals they name.
/// </summary>
/// <remarks>
///     gp is the one value the code sets with <c>lui gp</c> followed directly by <c>addiu gp</c> or <c>ori gp</c>,
///     the rule <see cref="PsxSpriteExpansionReader" /> uses; when the image sets none, or two that disagree,
///     gp-relative addresses are left unresolved. An access through any other base register is resolved only from a
///     <c>lui</c> of that register within the eight words before it with nothing in between that writes the register.
///     Branches are not followed.
/// </remarks>
internal readonly ref struct PsxMipsCode
{
    internal const uint ReturnToCaller = 0x03E00008;
    internal const uint JOpcode = 0x02;
    internal const uint JalOpcode = 0x03;
    internal const uint BeqOpcode = 0x04;
    internal const uint AddiuOpcode = 0x09;
    internal const uint SltiOpcode = 0x0A;
    internal const uint OriOpcode = 0x0D;
    internal const uint LuiOpcode = 0x0F;
    internal const uint LwOpcode = 0x23;
    internal const uint SbOpcode = 0x28;
    internal const uint ShOpcode = 0x29;
    internal const uint SwlOpcode = 0x2A;
    internal const uint SwOpcode = 0x2B;
    internal const uint SwrOpcode = 0x2E;
    internal const uint Swc2Opcode = 0x3A;
    internal const uint SrlFunction = 0x02;
    internal const uint JrFunction = 0x08;
    internal const uint JalrFunction = 0x09;
    internal const int V0 = 2;
    internal const int A0 = 4;
    internal const int A1 = 5;
    internal const int Gp = 28;

    private const int CodeOffset = 0x800;
    private const int LoadAddressOffset = 0x18;
    private const int LuiSearchWords = 8;
    private const uint UpperHalf = 0xFFFF0000;
    private const uint LuiGp = 0x3C1C0000;
    private const uint AddiuGp = 0x279C0000;
    private const uint OriGp = 0x379C0000;
    private const int Ra = 31;

    private readonly ReadOnlySpan<byte> _code;

    /// <summary>Reads the words of an image that starts with the PS-X EXE magic and holds code.</summary>
    /// <param name="executable">The whole PS-X EXE file, longer than its header.</param>
    internal PsxMipsCode(ReadOnlySpan<byte> executable)
    {
        _code = executable[CodeOffset..];
        Words = _code.Length / 4;
        LoadAddress = BinaryPrimitives.ReadUInt32LittleEndian(executable.Slice(LoadAddressOffset, 4));
        GlobalPointer = ReadGlobalPointer(_code, Words);
    }

    /// <summary>The whole words of code after the header.</summary>
    internal int Words { get; }

    /// <summary>The address the image's first code word is loaded at.</summary>
    internal uint LoadAddress { get; }

    /// <summary>The value the code gives gp, or null when it sets none or two.</summary>
    internal uint? GlobalPointer { get; }

    /// <summary>One code word.</summary>
    /// <param name="word">The word index, 0 to <see cref="Words" /> - 1.</param>
    internal uint this[int word] => BinaryPrimitives.ReadUInt32LittleEndian(_code.Slice(word * 4, 4));

    /// <summary>A five-bit register field of an instruction.</summary>
    /// <param name="instruction">The instruction.</param>
    /// <param name="shift">The field's lowest bit: 21 for rs, 16 for rt, 11 for rd, 6 for the shift amount.</param>
    /// <returns>The field.</returns>
    internal static int Field(uint instruction, int shift) => (int)((instruction >> shift) & 0x1F);

    /// <summary>The signed 16-bit immediate of an I-type instruction.</summary>
    /// <param name="instruction">The instruction.</param>
    /// <returns>The immediate.</returns>
    internal static int Immediate(uint instruction) => (short)(instruction & 0xFFFF);

    /// <summary>Whether an instruction writes a general register.</summary>
    /// <param name="instruction">The instruction.</param>
    /// <param name="register">The register; register 0 is never written.</param>
    /// <returns>Whether it does.</returns>
    internal static bool Writes(uint instruction, int register)
    {
        if (register == 0)
        {
            return false;
        }

        var opcode = instruction >> 26;
        if (opcode == 0)
        {
            // jr, syscall, break, mthi, mtlo, mult, multu, div and divu write no general register.
            var function = instruction & 0x3F;
            return function is not (0x08 or 0x0C or 0x0D or 0x11 or 0x13 or 0x18 or 0x19 or 0x1A or 0x1B) &&
                   Field(instruction, 11) == register;
        }

        if (opcode == JalOpcode)
        {
            return register == Ra;
        }

        // Immediate arithmetic, lui and the loads write rt, and so do mfc2 and cfc2.
        var writesTarget = opcode is (>= 0x08 and <= 0x0F) or (>= 0x20 and <= 0x26) ||
                           (opcode == 0x12 && Field(instruction, 21) is 0 or 2);
        return writesTarget && Field(instruction, 16) == register;
    }

    /// <summary>The <c>jal</c> that calls a word of this image.</summary>
    /// <param name="word">The called word.</param>
    /// <returns>The instruction.</returns>
    internal uint Call(int word) => (JalOpcode << 26) | (((LoadAddress + (uint)word * 4) >> 2) & 0x3FFFFFF);

    /// <summary>
    ///     Whether an instruction leaves the straight line of code: a branch, <c>j</c>, <c>jal</c>, <c>jr</c> or
    ///     <c>jalr</c>.
    /// </summary>
    /// <param name="instruction">The instruction.</param>
    /// <returns>Whether it does.</returns>
    internal static bool Transfers(uint instruction)
    {
        var opcode = instruction >> 26;
        return opcode is 0x01 or JOpcode or JalOpcode or (>= BeqOpcode and <= 0x07) ||
               (opcode == 0 && (instruction & 0x3F) is JrFunction or JalrFunction);
    }

    /// <summary>Whether an instruction calls a routine, which may change any caller-saved register.</summary>
    /// <param name="instruction">The instruction.</param>
    /// <returns>Whether it is <c>jal</c> or <c>jalr</c>.</returns>
    internal static bool IsCall(uint instruction) =>
        instruction >> 26 == JalOpcode || (instruction >> 26 == 0 && (instruction & 0x3F) == JalrFunction);

    /// <summary>Whether a call may change a register: at, v0-v1, a0-a3, t0-t9 and ra.</summary>
    /// <param name="register">The register.</param>
    /// <returns>Whether the calling convention leaves it to the called routine.</returns>
    internal static bool IsCallerSaved(int register) => register is (>= 1 and <= 15) or 24 or 25 or 31;

    /// <summary>
    ///     The word a conditional branch or a <c>j</c> continues at, or -1 for any other instruction or a target
    ///     outside the image. <c>jal</c> is left out: the call returns to the word after its delay slot.
    /// </summary>
    /// <param name="word">The instruction's word.</param>
    /// <returns>The target word, or -1.</returns>
    internal int BranchTarget(int word)
    {
        var instruction = this[word];
        var opcode = instruction >> 26;
        long target;
        if (opcode is 0x01 or (>= BeqOpcode and <= 0x07))
        {
            target = word + 1L + Immediate(instruction);
        }
        else if (opcode == JOpcode)
        {
            var next = LoadAddress + (uint)word * 4 + 4;
            target = (((next & 0xF0000000) | ((instruction & 0x3FFFFFF) << 2)) - (long)LoadAddress) / 4;
        }
        else
        {
            return -1;
        }

        return target >= 0 && target < Words ? (int)target : -1;
    }

    /// <summary>Reads the NUL-terminated printable ASCII string the image holds at an address.</summary>
    /// <param name="address">The string's first byte.</param>
    /// <param name="maximumLength">The most characters before the NUL.</param>
    /// <param name="text">The string, or null.</param>
    /// <returns>Whether the address is in the image and holds such a string of one character or more.</returns>
    internal bool TryReadString(uint address, int maximumLength, [NotNullWhen(true)] out string? text)
    {
        text = null;
        var offset = (long)address - LoadAddress;
        if (offset < 0 || offset >= _code.Length)
        {
            return false;
        }

        var bytes = _code[(int)offset..];
        var length = 0;
        while (length < bytes.Length && length <= maximumLength && bytes[length] != 0)
        {
            if (bytes[length] is < 0x20 or > 0x7E)
            {
                return false;
            }

            length++;
        }

        if (length == 0 || length > maximumLength || length == bytes.Length)
        {
            return false;
        }

        text = Encoding.ASCII.GetString(bytes[..length]);
        return true;
    }

    /// <summary>The first word in a window that matches, or -1.</summary>
    /// <param name="start">The window's first word; a part outside the image is skipped.</param>
    /// <param name="count">The window's length in words.</param>
    /// <param name="match">The test.</param>
    /// <returns>The word index, or -1.</returns>
    internal int Find(int start, int count, Func<uint, bool> match)
    {
        for (var word = Math.Max(0, start); word < Math.Min(Words, start + count); word++)
        {
            if (match(this[word]))
            {
                return word;
            }
        }

        return -1;
    }

    /// <summary>The nearest <c>jr ra</c> below a word, no further back than a limit, or -1.</summary>
    /// <param name="before">The word to search below.</param>
    /// <param name="limit">How many words back to look.</param>
    /// <returns>The word index of the return, or -1.</returns>
    internal int PreviousReturn(int before, int limit)
    {
        for (var word = before - 1; word >= Math.Max(0, before - limit); word--)
        {
            if (this[word] == ReturnToCaller)
            {
                return word;
            }
        }

        return -1;
    }

    /// <summary>The address a load or store reads or writes, when its base register's value is known.</summary>
    /// <param name="word">The load or store.</param>
    /// <returns>The address, or null.</returns>
    internal uint? DataAddress(int word)
    {
        var access = this[word];
        var baseRegister = Field(access, 21);
        if (baseRegister == Gp)
        {
            return GlobalPointer is { } gp ? unchecked(gp + (uint)Immediate(access)) : null;
        }

        for (var earlier = word - 1; earlier >= Math.Max(0, word - LuiSearchWords); earlier--)
        {
            var instruction = this[earlier];
            if (instruction >> 26 == LuiOpcode && Field(instruction, 16) == baseRegister)
            {
                return unchecked((instruction << 16) + (uint)Immediate(access));
            }

            if (Writes(instruction, baseRegister))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>The address a <c>lui r,hi</c> and an access through r with offset lo name.</summary>
    /// <param name="lui">The <c>lui</c>.</param>
    /// <param name="access">The load, store or addition holding the low half.</param>
    /// <returns>The address.</returns>
    internal static uint UpperAddress(uint lui, uint access) => unchecked((lui << 16) + (uint)Immediate(access));

    /// <summary>Whether an instruction is <c>lui r,hi</c> for a register.</summary>
    /// <param name="instruction">The instruction.</param>
    /// <param name="register">The register.</param>
    /// <returns>Whether it is.</returns>
    internal static bool IsLui(uint instruction, int register) =>
        (instruction & UpperHalf) == ((LuiOpcode << 26) | ((uint)register << 16));

    private static uint? ReadGlobalPointer(ReadOnlySpan<byte> code, int words)
    {
        uint? found = null;
        for (var word = 0; word + 1 < words; word++)
        {
            var upper = BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(word * 4, 4));
            var lower = BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(word * 4 + 4, 4));
            var lowerOpcode = lower & UpperHalf;
            if ((upper & UpperHalf) != LuiGp || (lowerOpcode != AddiuGp && lowerOpcode != OriGp))
            {
                continue;
            }

            var value = lowerOpcode == AddiuGp ? UpperAddress(upper, lower) : (upper << 16) | (lower & 0xFFFF);
            if (found is { } other && other != value)
            {
                return null;
            }

            found = value;
        }

        return found;
    }
}
