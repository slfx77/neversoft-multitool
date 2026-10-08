namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Summarizes complete frames without retaining compressed data or decoding audio.</summary>
/// <param name="FrameCount">The count of complete nonnegative frame groups.</param>
/// <param name="Width">First complete frame width, or zero when none exist.</param>
/// <param name="Height">First complete frame height, or zero when none exist.</param>
/// <param name="SectorsPerFrame">Exact denominator for the existing 150-sectors-per-second frame-rate assumption; ten means the 15 fps fallback.</param>
/// <param name="HasAudio">Whether any normalized sector has the audio submode bit.</param>
internal sealed record StrStreamMetadata(long FrameCount, int Width, int Height, long SectorsPerFrame, bool HasAudio)
{
    /// <summary>Gets the legacy double rate using the exact retained sector denominator.</summary>
    internal double FrameRate => 150.0 / SectorsPerFrame;
}
