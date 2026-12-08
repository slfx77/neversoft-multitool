// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The engine's vertical-blank counter Xblanks as one PlayStation build steps it, and the XblanksNow its render
///     setup latches, sampled from the time a view has been running.
/// </summary>
/// <remarks>
///     <para>
///         The vertical-blank callback adds one to Xblanks per vertical blank (clock C1), or adds
///         <see cref="XblankStep" /> to a 32-bit accumulator whose top 24 bits are Xblanks (Spider-Man 2: 256 in the
///         NTSC prototype, 307 in SLES_036.23, clock C2). M3d_RenderSetup latches the counter as
///         <c>XblanksThen = XblanksNow; XblanksNow = Xblanks</c> once per game frame; the wibble reads the absolute
///         XblanksNow, and each pulse advances by <c>XblanksNow - XblanksThen</c>, or by 1 when the counter went
///         backwards.
///     </para>
///     <para>
///         Every executable on hand runs at least <see cref="VblanksPerRenderSetup" /> vertical blanks per game frame
///         (the hand reading of 2026-12-07): THPS waits in MainLoop_End until two have passed since the frame
///         started, and Apocalypse, Spider-Man and Spider-Man 2 end each frame with waits that make it last
///         max(2, d + 1), d being the vertical blanks the frame's work crossed. No build calls VSync(n) in its loop. The view therefore latches at the proven floor, at every second vertical
///         blank, the first at vertical blank 0. Not read, and so not drawn: the longer frames the game takes under
///         load (Db_WaitRender and DrawSync retries), the step of one more or one fewer when the work before the
///         render setup crosses a vertical blank, and where in the pair the game latches.
///     </para>
///     <para>
///         The view starts with Xblanks and the accumulator at zero; THPS zeroes both at every level start, and in
///         the other builds only the phase of a wibble can differ. Pausing is the view's own: a paused view holds its
///         time.
///     </para>
/// </remarks>
/// <param name="VblanksPerSecond">The display's vertical blanks per second: 60000/1001 for NTSC, 50 for PAL.</param>
/// <param name="XblankStep">The accumulator's step per vertical blank in 256ths of an Xblank, or 256 for a plain counter.</param>
/// <param name="Accumulates">Whether Xblanks is the top 24 bits of a 32-bit accumulator.</param>
internal readonly record struct PsxVblankClock(double VblanksPerSecond, int XblankStep, bool Accumulates)
{
    /// <summary>The fewest vertical blanks of a game frame, and so between two render setups, in every build on hand.</summary>
    internal const int VblanksPerRenderSetup = 2;

    private const int StepShift = 8;
    private const double AccumulatorPeriod = 4294967296.0;
    private const long CounterPeriod = 1L << 32;

    /// <summary>The whole vertical blanks that have passed after a time.</summary>
    /// <param name="seconds">Seconds since the view started; finite and not negative.</param>
    /// <returns>The vertical blanks, rounded down.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The time is negative, not finite or too long to count.</exception>
    internal long VblanksAt(double seconds)
    {
        var vblanks = Math.Floor(seconds * VblanksPerSecond);
        if (!double.IsFinite(vblanks) || seconds < 0 || vblanks >= int.MaxValue * 1024.0)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds));
        }

        return (long)vblanks;
    }

    /// <summary>The vertical blank of the last render setup at or before a vertical blank.</summary>
    /// <param name="vblanks">Vertical blanks since the view started; not negative.</param>
    /// <returns>The render setup's vertical blank.</returns>
    internal static long RenderSetupAt(long vblanks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(vblanks);
        return vblanks - vblanks % VblanksPerRenderSetup;
    }

    /// <summary>The counter the callback has written after some vertical blanks.</summary>
    /// <param name="vblanks">Vertical blanks since the view started; not negative.</param>
    /// <returns>The counter, wrapped as the build wraps it.</returns>
    internal uint XblanksAt(long vblanks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(vblanks);
        if (!Accumulates)
        {
            return unchecked((uint)vblanks);
        }

        // acc += step each vertical blank, modulo 2^32; Xblanks = acc >> 8.
        return unchecked((uint)((ulong)vblanks * (ulong)XblankStep)) >> StepShift;
    }

    /// <summary>XblanksNow as the last render setup at or before a vertical blank latched it.</summary>
    /// <param name="vblanks">Vertical blanks since the view started; not negative.</param>
    /// <returns>The latched counter.</returns>
    internal uint XblanksNowAt(long vblanks) => XblanksAt(RenderSetupAt(vblanks));

    /// <summary>
    ///     The total of <c>XblanksNow - XblanksThen</c> over every render setup up to a vertical blank, taking 1
    ///     wherever the counter went backwards: how far each colour pulse has advanced.
    /// </summary>
    /// <param name="vblanks">Vertical blanks since the view started; not negative.</param>
    /// <returns>The pulse time, in Xblanks.</returns>
    internal long PulseTimeAt(long vblanks)
    {
        var latched = RenderSetupAt(vblanks);
        if (!Accumulates)
        {
            // Each step is the two vertical blanks between render setups, except where the counter passes 2^32: a
            // render setup falls exactly there, sees 0 below the last value, and takes 1.
            return latched - latched / CounterPeriod * (VblanksPerRenderSetup - 1);
        }

        // Between wraps of the accumulator the steps add up to the unwrapped counter. The first render setup after
        // the accumulator passes 2^32 sees the 24-bit counter fall back, and the pulse takes 1 instead of the step.
        var time = Unwrapped(latched);
        var wraps = (long)Math.Floor(latched * (double)XblankStep / AccumulatorPeriod);
        for (var wrap = 1L; wrap <= wraps; wrap++)
        {
            var passed = (long)Math.Ceiling(wrap * AccumulatorPeriod / XblankStep);
            var setup = RenderSetupAt(passed + VblanksPerRenderSetup - 1);
            time -= Unwrapped(setup) - Unwrapped(setup - VblanksPerRenderSetup) - 1;
        }

        return time;
    }

    private long Unwrapped(long vblanks) => (long)((ulong)vblanks * (ulong)XblankStep >> StepShift);
}
