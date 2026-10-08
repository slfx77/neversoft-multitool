namespace NeversoftMultitool.Core.Formats.Vid1;

/// <summary>Validated video timing and dimensions without retaining compressed frames.</summary>
/// <param name="Width">Positive coded image width.</param>
/// <param name="Height">Positive coded image height.</param>
/// <param name="FrameCount">Positive declared count used to check the complete container census.</param>
/// <param name="FrameRateNumerator">Positive frame-rate numerator.</param>
/// <param name="FrameRateDenominator">Positive frame-rate denominator.</param>
internal sealed record Vid1VideoHeader(int Width, int Height, int FrameCount,
    int FrameRateNumerator, int FrameRateDenominator);
