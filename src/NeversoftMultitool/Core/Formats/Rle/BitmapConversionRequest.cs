namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Captures one original bitmap input, interpretation and planned output before a job begins.</summary>
/// <param name="Source">The exact file or archive occurrence retained through the job by its caller.</param>
/// <param name="Width">Optional RLE/BMR width; self-described inputs ignore it.</param>
/// <param name="OutputPath">The output assigned by the complete batch's bitmap path planner.</param>
internal sealed record BitmapConversionRequest(AssetSource Source, int? Width, string OutputPath);
