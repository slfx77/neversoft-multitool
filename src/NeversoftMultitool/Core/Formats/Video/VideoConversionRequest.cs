using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Captures one video occurrence and its caller-planned destination without importing GUI rows.</summary>
/// <param name="Source">The borrowed source; its owner must retain the underlying resources until the job finishes.</param>
/// <param name="FileName">The original leaf name used by archive staging and game-specific routing.</param>
/// <param name="RelativePath">The original relative occurrence path retained with the result.</param>
/// <param name="OutputDirectory">The captured destination directory.</param>
/// <param name="OutputStem">The preplanned output stem, or null for the converter's existing naming rule.</param>
/// <param name="Progress">Optional per-file progress on the converter's reporting thread.</param>
public sealed record VideoConversionRequest(AssetSource Source, string FileName, string RelativePath,
    string OutputDirectory, string? OutputStem = null, IProgress<double>? Progress = null);
