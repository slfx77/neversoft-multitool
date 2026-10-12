namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Reports one bitmap conversion without keeping its decoded pixel arrays alive in a batch result.</summary>
/// <param name="Success">Whether the bitmap was decoded and its outputs completed.</param>
/// <param name="LevelsWritten">The complete output-level count, or one for an unchanged in-place PNG.</param>
/// <param name="ErrorMessage">The existing decoder or input/output failure text, when conversion failed.</param>
/// <param name="Width">The decoded width without retaining decoded pixel storage.</param>
/// <param name="Height">The decoded height without retaining decoded pixel storage.</param>
/// <param name="WidthAutoDetected">Whether the existing decoder selected the width automatically.</param>
/// <param name="InputRetirement">A failed input owner retained before the caller's source lease, or null.</param>
internal sealed record BitmapConversionOutcome(bool Success, int LevelsWritten, string? ErrorMessage,
    int Width = 0, int Height = 0, bool WidthAutoDetected = false, IAsyncDisposable? InputRetirement = null);
