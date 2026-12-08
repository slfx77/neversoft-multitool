// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The CPU reference for M3d_PreprocessPulsingColours on the PS1 packet route: the colour-table bytes one pulse
///     holds after its pulse time, and the packet colour a corner then receives.
/// </summary>
/// <remarks>
///     <para>
///         Every executable on hand runs the same walk and interpolation (THPS2 prototype 0x80097CD0 and its
///         equivalents): <c>t += dt</c>, then while <c>t &gt;= Interval[ListPos]</c> the interval is taken off and the
///         list position moves on, wrapping to 0; <c>IR0 = (t &lt;&lt; 12) / Interval</c>; the GTE's GPL with sf=1 on
///         the key bytes scaled by 16 leaves <c>c0 + floor((c1 - c0) * IR0 / 4096)</c> per channel; the word written is
///         <c>r | g &lt;&lt; 8 | b &lt;&lt; 16</c>. The pulse time is the total of the render setups' <c>dt</c>
///         (<see cref="PsxVblankClock.PulseTimeAt" />), and walking it at once from the serialized list position and
///         time gives the same bytes as walking each <c>dt</c> in turn.
///     </para>
///     <para>
///         A pulse whose intervals are all zero never leaves the walk in the engine, so the game hangs; the evaluator
///         holds its serialized key, and the packet route leaves such a file out
///         (<see cref="PsxPacketSurfaceAdmission" />).
///     </para>
///     <para>
///         An unlit Gouraud corner's packet colour is the colour-table entry itself (bytes / 255). An engine-lit corner's
///         packet colour is the entry times the light <c>M3dAsm_GetDynamicLighting</c> stored for its normal
///         (<see cref="PsxEngineLight.Shade" />), which the pulse does not change; where ProcessPolys reads that entry
///         is cited on <see cref="PsxLitColourPulse" />.
///     </para>
/// </remarks>
internal static class PsxPacketPulseClock
{
    /// <summary>The colour-table bytes a pulse holds after its pulse time.</summary>
    /// <param name="keys">The pulse's keys, at least one.</param>
    /// <param name="keyIndex">The serialized list position.</param>
    /// <param name="accumulator">The serialized time in the current key.</param>
    /// <param name="pulseTime">The total of the render setups' <c>dt</c> since the serialized state; not negative.</param>
    /// <returns>Red, green and blue as the engine writes them.</returns>
    internal static (byte R, byte G, byte B) Evaluate(IReadOnlyList<PsxColourPulseKey> keys, byte keyIndex,
        byte accumulator, long pulseTime)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentOutOfRangeException.ThrowIfNegative(pulseTime);
        var intervals = new byte[keys.Count];
        for (var index = 0; index < intervals.Length; index++)
        {
            intervals[index] = keys[index].Interval;
        }

        var playhead = PsxColourPulseEvaluator.Locate(intervals, keyIndex, accumulator + pulseTime);
        var from = keys[playhead.KeyIndex];
        var to = keys[playhead.NextKeyIndex];
        return (
            (byte)PsxColourPulseEvaluator.InterpolateChannel(from.R, to.R, playhead.Weight),
            (byte)PsxColourPulseEvaluator.InterpolateChannel(from.G, to.G, playhead.Weight),
            (byte)PsxColourPulseEvaluator.InterpolateChannel(from.B, to.B, playhead.Weight));
    }

    /// <summary>The packet colour of an unlit corner whose colour-table entry holds these bytes.</summary>
    /// <param name="entry">The colour-table bytes.</param>
    /// <returns>The normalized opaque packet colour.</returns>
    internal static Vector4 Unlit((byte R, byte G, byte B) entry) =>
        new(entry.R / 255f, entry.G / 255f, entry.B / 255f, 1f);

    /// <summary>The packet colour of an engine-lit corner whose colour-table entry holds these bytes.</summary>
    /// <param name="entry">The colour-table bytes.</param>
    /// <param name="light">The light stored for the corner's normal.</param>
    /// <returns>The normalized opaque packet colour.</returns>
    internal static Vector4 Lit((byte R, byte G, byte B) entry, (int R, int G, int B) light) =>
        Unlit(PsxEngineLight.Shade(entry.R, entry.G, entry.B, light));
}
