// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Reads the heads THPS2's editor adds in code after cretex.bin's last shoe.</summary>
/// <remarks>
///     <para>
///         After cretex.bin, the part-list reader (SLUS_010.66 0x8006E908) runs three cases (0x8006F0EC to 0x8006F2B0),
///         each building a head entry from string literals and adding it after the last shoe, which is where the
///         pre-made skaters' code-head ids point. The entry is filled as a cretex.bin head is (0x8006EA20 to
///         0x8006EB10): the hair geometry at +8, the label at +0x18, then the face and, for the second case, a top,
///         registered by name. The entry is marked hidden, so the menu skips it. The heads are Connor Jewett's
///         {slick, connor, connor_2.bmp}, Hudson's {caphelmet, hudson, hudson_2.bmp, helmet_0.bmp} and Robert Earl's
///         {afrowhite, earl, robert_2.bmp}.
///     </para>
///     <para>
///         The routine is found by its literals, not its address: a string literal (an <c>addiu</c> completing a
///         <c>lui</c> of the same register) that spells a cretex.bin head geometry occurs in this one function only.
///         Within the function, each geometry literal starts a head, and the literals laid out after it, up to the
///         next, are its label (the one without .bmp) and its textures, face first. GCC lays a function's literals
///         out in source order, which here is the order of the three cases. THPS3's and THPS4's executables name no
///         head geometry and add no head.
///     </para>
/// </remarks>
internal static class ThpsCreateCodeHeads
{
    private const int LiteralSearchWords = 32;
    private const int MaximumLiteral = 31;
    private const int FunctionSearchWords = 0x2000;
    private const string TextureSuffix = ".bmp";
    private const int ToneCharacter = 7;

    /// <summary>Reads the heads added in code.</summary>
    /// <param name="executable">The whole boot executable.</param>
    /// <param name="parts">The build's cretex.bin part list.</param>
    /// <returns>The heads in the order the game adds them; empty when the executable adds none; null when it names head
    ///     geometries in a way this reader does not follow.</returns>
    internal static IReadOnlyList<ThpsCreateHead>? Read(ReadOnlySpan<byte> executable, ThpsCreateParts parts)
    {
        var code = new PsxMipsCode(executable);
        var geometries = parts.Heads.Select(static head => head.Geometry).ToHashSet(StringComparer.Ordinal);
        var named = new List<int>();
        for (var word = 0; word < code.Words; word++)
        {
            if (Literal(code, word) is { } text && geometries.Contains(text.Text))
            {
                named.Add(word);
            }
        }

        if (named.Count == 0)
        {
            return [];
        }

        var start = code.PreviousReturn(named[0], FunctionSearchWords);
        var end = code.Find(named[0], FunctionSearchWords, static instruction => instruction == PsxMipsCode.ReturnToCaller);
        if (start < 0 || end < named[^1])
        {
            return null;
        }

        var first = Literal(code, named[0])!.Value.Address;
        var literals = new SortedDictionary<uint, string>();
        for (var word = start + 2; word <= end; word++)
        {
            if (Literal(code, word) is { } literal && literal.Address >= first)
            {
                literals[literal.Address] = literal.Text;
            }
        }

        return Group([.. literals.Values], geometries);
    }

    private static List<ThpsCreateHead>? Group(IReadOnlyList<string> literals, HashSet<string> geometries)
    {
        var heads = new List<ThpsCreateHead>();
        string? geometry = null;
        string? label = null;
        var textures = new List<string>();
        for (var index = 0; index <= literals.Count; index++)
        {
            var literal = index < literals.Count ? literals[index] : null;
            if (literal is null || geometries.Contains(literal))
            {
                if (geometry is not null)
                {
                    if (label is null || textures.Count is < 1 or > 2 || textures[0].Length <= ToneCharacter ||
                        !char.IsAsciiDigit(textures[0][ToneCharacter]))
                    {
                        return null;
                    }

                    heads.Add(new ThpsCreateHead(geometry, textures[0], textures.Count > 1 ? textures[1] : null, label,
                        true, textures[0][ToneCharacter] - '0'));
                }

                (geometry, label) = (literal, null);
                textures.Clear();
            }
            else if (literal.EndsWith(TextureSuffix, StringComparison.OrdinalIgnoreCase))
            {
                textures.Add(literal);
            }
            else if (label is null && textures.Count == 0)
            {
                label = literal;
            }
            else
            {
                return null;
            }
        }

        return heads;
    }

    // A string literal an addiu forms with a lui of its source register, earlier in the same straight line of code. A
    // transfer directly before the addiu is allowed: the addiu is its delay slot.
    private static (uint Address, string Text)? Literal(PsxMipsCode code, int word)
    {
        var instruction = code[word];
        if (instruction >> 26 != PsxMipsCode.AddiuOpcode)
        {
            return null;
        }

        var register = PsxMipsCode.Field(instruction, 21);
        for (var earlier = word - 1; earlier >= Math.Max(0, word - LiteralSearchWords); earlier--)
        {
            var candidate = code[earlier];
            if (PsxMipsCode.IsLui(candidate, register))
            {
                var address = PsxMipsCode.UpperAddress(candidate, instruction);
                return code.TryReadString(address, MaximumLiteral, out var text) ? (address, text) : null;
            }

            if (PsxMipsCode.Writes(candidate, register) || (earlier < word - 1 && PsxMipsCode.Transfers(candidate)))
            {
                return null;
            }
        }

        return null;
    }
}
