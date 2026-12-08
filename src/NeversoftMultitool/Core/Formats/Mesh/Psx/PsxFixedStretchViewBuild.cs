// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Finds, for <see cref="PsxSpriteExpansionReader" />, the camera view build of a game without SetResolution,
///     which stretches view row 0 by a constant of its own: Apocalypse's, by 8/5.
/// </summary>
/// <remarks>
///     Apocalypse (SLUS_003.73) builds the view at camera+0x74 in its render setup. The loop at 0x8007EA6C, with the
///     camera in a1, copies the camera's inverse rows at +84, +90 and +96 to +116, +122 and +128 one column per pass
///     for three passes: <c>lh v1,84(a1); nop; sll v1,v1,3; mult v1,a2; addiu s2,s2,1; lhu v0,90(a1);
///     lhu a0,96(a1); sra v1,v1,31; sh v0,122(a1); sh a0,128(a1); mfhi a3; sra v0,a3,1; subu v0,v0,v1;
///     sh v0,116(a1); slti v0,s2,3; bnez v0,loop; addiu a1,a1,2</c>. Row 0 is shifted left by 3 and divided by 5,
///     rounded toward zero, through the high word of a multiply by 0x66666667, which
///     <c>lui a2,0x6666; ori a2,a2,0x6667</c> loads just before the loop (0x8007EA60); rows 1 and 2 are copied. The
///     loop must occur exactly once with its multiplier, and then gives the stretch 8/5 with row 1 left at one.
/// </remarks>
internal static class PsxFixedStretchViewBuild
{
    /// <summary>The numerator of the stretch: the loop shifts row 0 left by 3.</summary>
    internal const int Numerator = 8;

    /// <summary>The denominator of the stretch: the multiply by 0x66666667 and the shift right by 1.</summary>
    internal const int Denominator = 5;

    /// <summary><c>lui a2,0x6666</c>: the upper half of the multiplier that divides by five.</summary>
    private const uint LuiMultiplier = 0x3C066666;

    /// <summary><c>ori a2,a2,0x6667</c>: the lower half of that multiplier, 0x66666667.</summary>
    private const uint OriMultiplier = 0x34C66667;

    /// <summary>a2, the register the multiplier is loaded into.</summary>
    private const int MultiplierRegister = 6;

    /// <summary>How many words before the loop the multiplier's <c>ori</c> may be.</summary>
    private const int MultiplierDistance = 4;

    /// <summary>The loop's seventeen words, as the remarks list them.</summary>
    private static readonly uint[] Loop =
    [
        0x84A30054, 0x00000000, 0x000318C0, 0x00660018, 0x26520001, 0x94A2005A, 0x94A40060, 0x00031FC3,
        0xA4A2007A, 0xA4A40080, 0x00003810, 0x00071043, 0x00431023, 0xA4A20074, 0x2A420003, 0x1440FFF0,
        0x24A50002
    ];

    /// <summary>Checks that the code has exactly one such loop with its multiplier loaded just before it.</summary>
    /// <param name="code">The executable's code; it has no SetResolution body.</param>
    /// <param name="reason">Why the stretch is not established; empty when it is.</param>
    /// <returns>True when the stretch is <see cref="Numerator" /> / <see cref="Denominator" />.</returns>
    internal static bool TryMatch(PsxMipsCode code, out string reason)
    {
        var builds = 0;
        for (var word = 0; word + Loop.Length <= code.Words; word++)
        {
            if (IsLoop(code, word) && LoadsMultiplier(code, word))
            {
                builds++;
            }
        }

        reason = builds switch
        {
            1 => string.Empty,
            0 => "The executable has no SetResolution body and no camera view build that scales row 0 by 8/5.",
            _ => $"The executable has no SetResolution body and {builds} camera view builds that scale row 0 by " +
                 "8/5, not one."
        };
        return builds == 1;
    }

    /// <summary>Whether the loop's words start at a word.</summary>
    private static bool IsLoop(PsxMipsCode code, int word)
    {
        for (var index = 0; index < Loop.Length; index++)
        {
            if (code[word + index] != Loop[index])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     Whether <c>lui a2,0x6666; ori a2,a2,0x6667</c> ends at most four words before the loop, with nothing in
    ///     between that writes a2.
    /// </summary>
    private static bool LoadsMultiplier(PsxMipsCode code, int loop)
    {
        for (var word = loop - 1; word >= Math.Max(1, loop - MultiplierDistance); word--)
        {
            var instruction = code[word];
            if (instruction == OriMultiplier)
            {
                return code[word - 1] == LuiMultiplier;
            }

            if (PsxMipsCode.Writes(instruction, MultiplierRegister))
            {
                return false;
            }
        }

        return false;
    }
}
