namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Reports one bitmap conversion without keeping its decoded pixel arrays alive in a batch result.</summary>
/// <param name="Success">Whether the bitmap was decoded and its outputs completed.</param>
/// <param name="LevelsWritten">The complete output-level count, or one for an unchanged in-place PNG.</param>
/// <param name="ErrorMessage">The existing decoder or input/output failure text, when conversion failed.</param>
internal sealed record BitmapConversionOutcome(bool Success, int LevelsWritten, string? ErrorMessage);
