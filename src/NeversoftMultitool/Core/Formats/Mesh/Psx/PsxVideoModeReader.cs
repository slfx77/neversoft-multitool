// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads whether a build drives a PAL display from the libgpu SetVideoMode and GetVideoMode in its code, not from
///     the region its header names.
/// </summary>
/// <remarks>
///     <para>
///         SetVideoMode returns the old mode and stores the new one: <c>lui v0,hi; lw v0,lo(v0); lui at,hi; jr ra;
///         sw a0,lo(at)</c>. GetVideoMode follows it directly, and PutDispEnv calls it to choose the display's PAL bit:
///         <c>lui v0,hi; lw v0,lo(v0); jr ra</c> on the same word, or a getter that returns 0 whatever the word holds
///         (<c>addi v0,zero,0</c>). The display is PAL only when every call of the setter passes 1
///         (<c>addiu a0,zero,1</c> in its delay slot) and the getter reads the word.
///     </para>
///     <para>
///         Read this way, HARNESS.EXE of the Spider-Man 2000-2-4 demo calls SetVideoMode(1) once (0x8007B71C) and its
///         getter (0x80097A58) reads the word, so it drives PAL although its header names North America; Spider-Man 2
///         SLES_036.23 also calls SetVideoMode(1) (0x80077778) but its getter (0x80096FD0) returns 0, so the image as
///         stored drives NTSC timing although its header names Europe. Apocalypse links a setter that nothing calls,
///         and every other executable on hand links none. An image with no setter and getter pair is taken as NTSC:
///         libgpu starts the word at 0, and the hand reading of 2026-12-07 found no other store to it in any
///         executable on hand. A setter called with anything but a constant 0 or 1, or two pairs, leaves the mode
///         unread. That PutDispEnv calls the adjacent getter is not read here; the hand reading found it in HARNESS
///         (0x8008E450) and SLES_036.23 (0x8008EA84).
///     </para>
/// </remarks>
internal static class PsxVideoModeReader
{
    private const int SetterWords = 5;
    private const int GetterWords = 3;
    private const uint LoadV0 = 0x8C420000;
    private const uint UpperHalf = 0xFFFF0000;
    private const uint StoreA0ThroughAt = 0xAC240000;
    private const uint LoadA0Immediate = 0x24040000;
    private const uint AddiV0Zero = 0x20020000;
    private const uint AddiuV0Zero = 0x24020000;
    private const int V0 = 2;
    private const int At = 1;
    private const int NtscMode = 0;
    private const int PalMode = 1;

    /// <summary>Reads the video mode the code sets.</summary>
    /// <param name="code">The image.</param>
    /// <param name="pal">Whether the display is PAL.</param>
    /// <returns>Whether the mode was read.</returns>
    internal static bool TryRead(in PsxMipsCode code, out bool pal)
    {
        pal = false;
        var pairs = 0;
        for (var setter = 0; setter + SetterWords + GetterWords <= code.Words; setter++)
        {
            if (SetterWord(in code, setter) is not { } word)
            {
                continue;
            }

            var getter = setter + SetterWords;
            var reads = GetterReads(in code, getter, word);
            if (!reads && !GetterReturnsZero(in code, getter))
            {
                continue;
            }

            pairs++;
            if (!TryReadMode(in code, setter, out var mode))
            {
                return false;
            }

            pal = mode == PalMode && reads;
        }

        return pairs <= 1;
    }

    /// <summary>The word a SetVideoMode-shaped routine at a word stores a0 to, or null.</summary>
    private static uint? SetterWord(in PsxMipsCode code, int word)
    {
        var loadUpper = code[word];
        var load = code[word + 1];
        var storeUpper = code[word + 2];
        var store = code[word + 4];
        if (!PsxMipsCode.IsLui(loadUpper, V0) || (load & UpperHalf) != LoadV0 || !PsxMipsCode.IsLui(storeUpper, At) ||
            code[word + 3] != PsxMipsCode.ReturnToCaller || (store & UpperHalf) != StoreA0ThroughAt)
        {
            return null;
        }

        var loaded = PsxMipsCode.UpperAddress(loadUpper, load);
        return loaded == PsxMipsCode.UpperAddress(storeUpper, store) ? loaded : null;
    }

    private static bool GetterReads(in PsxMipsCode code, int word, uint modeWord)
    {
        var upper = code[word];
        var load = code[word + 1];
        return PsxMipsCode.IsLui(upper, V0) && (load & UpperHalf) == LoadV0 &&
               code[word + 2] == PsxMipsCode.ReturnToCaller && PsxMipsCode.UpperAddress(upper, load) == modeWord;
    }

    private static bool GetterReturnsZero(in PsxMipsCode code, int word) =>
        code[word] is AddiV0Zero or AddiuV0Zero &&
        (code[word + 1] == PsxMipsCode.ReturnToCaller || code[word + 2] == PsxMipsCode.ReturnToCaller);

    /// <summary>The one constant mode every call of the setter passes; 0 when nothing calls it.</summary>
    private static bool TryReadMode(in PsxMipsCode code, int setter, out int mode)
    {
        mode = NtscMode;
        int? found = null;
        var call = code.Call(setter);
        for (var word = 0; word + 1 < code.Words; word++)
        {
            if (code[word] != call)
            {
                continue;
            }

            var delay = code[word + 1];
            var passed = PsxMipsCode.Immediate(delay);
            if ((delay & UpperHalf) != LoadA0Immediate || passed is not (NtscMode or PalMode) ||
                (found is { } other && other != passed))
            {
                return false;
            }

            found = passed;
        }

        mode = found ?? NtscMode;
        return true;
    }
}
