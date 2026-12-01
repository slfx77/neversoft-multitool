// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Samples one original rider clip at its authored base duration.</summary>
internal sealed class J2meRiderClipTiming
{
    private readonly bool _usesMilliseconds;
    internal int DurationMilliseconds { get; }
    internal int Mode { get; }
    internal bool Loops => Mode == 0;

    private J2meRiderClipTiming(int durationMilliseconds, int mode, bool usesMilliseconds = false)
    {
        DurationMilliseconds = durationMilliseconds;
        Mode = mode;
        _usesMilliseconds = usesMilliseconds;
    }

    internal static J2meRiderClipTiming? FromDurationUnits(int durationUnits50Ms, int mode) =>
        durationUnits50Ms is >= 1 and <= byte.MaxValue && mode is 0 or 2
            ? new J2meRiderClipTiming(durationUnits50Ms * 50, mode)
            : null;

    internal static J2meRiderClipTiming? FromMilliseconds(int durationMilliseconds, bool loops) =>
        durationMilliseconds > 0 ? new J2meRiderClipTiming(durationMilliseconds, loops ? 0 : 2, usesMilliseconds: true) : null;

    internal (int Phase, bool IsComplete) Sample(long elapsedMilliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elapsedMilliseconds);

        var complete = !Loops && elapsedMilliseconds >= DurationMilliseconds;
        var clipMilliseconds = Loops
            ? (int)(elapsedMilliseconds % DurationMilliseconds)
            : (int)Math.Min(elapsedMilliseconds, DurationMilliseconds);
        var phase = _usesMilliseconds
            ? clipMilliseconds
            : NormalizePhase(PhaseAt(clipMilliseconds, DurationMilliseconds), Mode);
        return (phase, complete);
    }

    // Both games divide between two separate eight-bit shifts using Java int32 arithmetic.
    internal static int PhaseAt(int elapsedMilliseconds, int durationMilliseconds, int repetitions = 1) =>
        unchecked(((elapsedMilliseconds << 8) * repetitions / durationMilliseconds) << 8);

    internal static int NormalizePhase(int phase, int mode) =>
        mode == 0 ? phase & ushort.MaxValue : Math.Clamp(phase, 0, ushort.MaxValue);
}
