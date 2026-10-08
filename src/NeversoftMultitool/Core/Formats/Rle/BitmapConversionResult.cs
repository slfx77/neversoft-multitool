namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Reports existing decoded bitmap metadata and the successful output-level count.</summary>
/// <param name="Decoded">The original bitmap decoder result, including failure information and pixel format.</param>
/// <param name="LevelsWritten">The number of complete PNG levels, or one for an unchanged in-place PNG.</param>
internal sealed record BitmapConversionResult(RleConversionResult Decoded, int LevelsWritten);
