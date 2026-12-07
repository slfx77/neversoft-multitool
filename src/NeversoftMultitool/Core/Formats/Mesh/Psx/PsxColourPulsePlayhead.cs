namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Where a colour pulse's key walk stops, as M3d_PreprocessPulsingColours
///     leaves it: the current key (the start colour), the key it blends toward
///     and the time already spent in the current key.
/// </summary>
/// <param name="KeyIndex">
///     The current key. It is never a zero-interval key unless every interval
///     of the pulse is zero.
/// </param>
/// <param name="NextKeyIndex">The key after the current one, wrapping to key 0 after the last.</param>
/// <param name="Time">Vertical blanks already spent in the current key, <c>0 &lt;= Time &lt; Interval</c>.</param>
/// <param name="Interval">
///     The current key's interval in vertical blanks. Zero only for a pulse whose
///     intervals are all zero, which holds its key.
/// </param>
public readonly record struct PsxColourPulsePlayhead(int KeyIndex, int NextKeyIndex, int Time, int Interval)
{
    /// <summary>
    ///     The engine's GTE interpolation weight <c>IR0 = (t &lt;&lt; 12) / Interval</c>,
    ///     an integer division in 0..4095 (4096 would be the next key). Zero for a
    ///     held pulse.
    /// </summary>
    public int Weight => Interval == 0 ? 0 : (Time << 12) / Interval;
}
