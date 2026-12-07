using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Evaluates a PS1 colour pulse (tagged chunk 7) at a point in time with the
///     arithmetic of the engine's M3d_PreprocessPulsingColours (THPS2 prototype;
///     the Spider-Man final routine differs only in addresses).
///     <para>
///         Clock: each render setup advances the playhead by
///         <c>XblanksNow - XblanksThen</c>, the vertical-blank count (60 per
///         second on NTSC), so intervals are in 60 Hz frames — the same counter
///         the UV wibble reads.
///     </para>
///     <para>
///         Walk: <c>t += dt; while (t &gt;= Interval[current]) { t -= Interval;
///         current = (current + 1) % count; }</c>. A key whose Interval is 0 is
///         therefore passed through in the same tick and never becomes the
///         current key; it is only the target of the key before it. If every
///         interval is zero the engine never leaves that loop and the game hangs;
///         here such a pulse holds its serialized current key.
///     </para>
///     <para>
///         Interpolation: the weight is <c>IR0 = (t &lt;&lt; 12) / Interval[current]</c>
///         (integer division), and GTE GPL (sf=1) on the colours scaled by 16
///         yields, per channel, <c>c0 + floor((c1 - c0) * IR0 / 4096)</c>,
///         saturated to 0..255. Rounding is toward minus infinity, so a falling
///         channel drops a whole byte as soon as t &gt; 0.
///     </para>
///     <para>
///         Frame 0 reproduces the serialized pre-tick playhead, which is exactly
///         what the static palette bake writes. Anything that animates a pulse
///         must agree with the bake at frame 0.
///     </para>
/// </summary>
public static class PsxColourPulseEvaluator
{
    /// <summary>The GTE fixed-point one: an <c>IR0</c> of 4096 is a weight of 1.</summary>
    public const int WeightOne = 4096;

    private const int WeightShift = 12;

    /// <summary>
    ///     How far a normalized key difference may sit from a whole number of
    ///     bytes and still be stepped as bytes. Packet keys pass through float
    ///     scale factors (textured modulation is ×255/128 then ×128/255), which
    ///     leaves about 1e-4 of a byte; a transformed key that is genuinely not
    ///     byte-aligned misses by far more.
    /// </summary>
    private const double WholeByteTolerance = 1e-3;

    /// <summary>
    ///     RGB in the ordinary 0..255 domain at <paramref name="frameOffset" />
    ///     frames past the pulse's serialized playhead. Every component is a whole
    ///     number, exactly the byte the engine writes into the colour table.
    /// </summary>
    public static Vector3 Evaluate(
        PsxColourPulseKey[] keys,
        byte initialKeyIndex,
        byte initialTimeAccumulator,
        int frameOffset = 0)
    {
        if (keys.Length == 0)
        {
            return Vector3.Zero;
        }

        var intervals = new byte[keys.Length];
        for (var index = 0; index < keys.Length; index++)
        {
            intervals[index] = keys[index].Interval;
        }

        var playhead = Locate(intervals, initialKeyIndex, (long)initialTimeAccumulator + frameOffset);
        var current = keys[playhead.KeyIndex];
        var next = keys[playhead.NextKeyIndex];
        var weight = playhead.Weight;
        return new Vector3(
            InterpolateChannel(current.R, next.R, weight),
            InterpolateChannel(current.G, next.G, weight),
            InterpolateChannel(current.B, next.B, weight));
    }

    /// <summary>
    ///     Runs the engine's key walk from the serialized key over
    ///     <paramref name="time" /> vertical blanks (the serialized accumulator
    ///     plus any frames since).
    /// </summary>
    /// <param name="intervals">Each key's interval, in key order. Must not be empty.</param>
    /// <param name="initialKeyIndex">The serialized current key; out-of-range values start at key 0.</param>
    /// <param name="time">Vertical blanks past the start of the serialized key; may be negative.</param>
    public static PsxColourPulsePlayhead Locate(IReadOnlyList<byte> intervals, int initialKeyIndex, long time)
    {
        ArgumentNullException.ThrowIfNull(intervals);
        var count = intervals.Count;
        if (count == 0)
        {
            throw new ArgumentException("A colour pulse needs at least one key.", nameof(intervals));
        }

        var keyIndex = (uint)initialKeyIndex < (uint)count ? initialKeyIndex : 0;
        var cycle = CycleFrames(intervals);
        if (cycle == 0)
        {
            // Every interval is zero: the engine's walk never ends (the game
            // hangs). Hold the serialized key instead.
            return new PsxColourPulsePlayhead(keyIndex, (keyIndex + 1) % count, 0, 0);
        }

        // Fold the playhead into one cycle BEFORE walking. The walk is periodic
        // in the cycle length, so this equals the engine's walk over every lap,
        // and a far-future playhead cannot exhaust a bounded walk and freeze
        // the pulse on a clamped blend.
        var t = (int)((time % cycle + cycle) % cycle);

        // A zero-interval key always satisfies t >= 0 and is passed through.
        // Within one lap the subtracted intervals total the cycle, which exceeds
        // t, so the walk stops within count steps; the bound only states that.
        for (var step = 0; step < count && t >= intervals[keyIndex]; step++)
        {
            t -= intervals[keyIndex];
            keyIndex = (keyIndex + 1) % count;
        }

        return new PsxColourPulsePlayhead(keyIndex, (keyIndex + 1) % count, t, intervals[keyIndex]);
    }

    /// <summary>
    ///     One colour channel as GTE GPL (sf=1) leaves it:
    ///     <c>from + floor((to - from) * weight / 4096)</c>, saturated to 0..255.
    /// </summary>
    /// <param name="from">The current key's byte.</param>
    /// <param name="to">The next key's byte.</param>
    /// <param name="weight">The playhead's <see cref="PsxColourPulsePlayhead.Weight" />.</param>
    public static int InterpolateChannel(int from, int to, int weight)
    {
        // Arithmetic shift: a negative product rounds toward minus infinity,
        // as the GTE's MAC >> 12 does.
        return Math.Clamp(from + (((to - from) * weight) >> WeightShift), 0, byte.MaxValue);
    }

    /// <summary>
    ///     The same engine rounding for keys already normalized as byte / 255 —
    ///     the PS1 packet keys an exported channel carries. A key pair a whole
    ///     number of bytes apart steps exactly as <see cref="InterpolateChannel" />;
    ///     a transformed pair that is not (a quarter-rate additive alpha) is
    ///     floored in whole bytes of its own difference, which keeps it within
    ///     one byte of the continuous value. A v6 channel has no packet: the
    ///     colour drawn from its linear keys is a continuous lerp, so this
    ///     rounding does not describe it.
    /// </summary>
    public static float InterpolateNormalized(float from, float to, int weight)
    {
        var bytes = ((double)to - from) * byte.MaxValue;
        var wholeBytes = Math.Round(bytes);
        var step = Math.Abs(bytes - wholeBytes) <= WholeByteTolerance
            ? ((int)wholeBytes * weight) >> WeightShift
            : Math.Floor(bytes * weight / WeightOne);
        return (float)(from + step / byte.MaxValue);
    }

    /// <summary>
    ///     <see cref="InterpolateNormalized(float, float, int)" /> for every
    ///     component of a packet key, alpha included.
    /// </summary>
    public static Vector4 InterpolateNormalized(Vector4 from, Vector4 to, int weight)
    {
        return new Vector4(
            InterpolateNormalized(from.X, to.X, weight),
            InterpolateNormalized(from.Y, to.Y, weight),
            InterpolateNormalized(from.Z, to.Z, weight),
            InterpolateNormalized(from.W, to.W, weight));
    }

    /// <summary>
    ///     Frames for one full cycle through the key list. Zero when every
    ///     interval is zero, i.e. the pulse holds a single colour forever.
    /// </summary>
    public static int CycleFrames(PsxColourPulseKey[] keys)
    {
        var total = 0;
        foreach (var key in keys)
        {
            total += key.Interval;
        }

        return total;
    }

    /// <summary>
    ///     <see cref="CycleFrames(PsxColourPulseKey[])" /> for an exported
    ///     channel's interval list.
    /// </summary>
    public static int CycleFrames(IReadOnlyList<byte> intervals)
    {
        var total = 0;
        for (var index = 0; index < intervals.Count; index++)
        {
            total += intervals[index];
        }

        return total;
    }
}
