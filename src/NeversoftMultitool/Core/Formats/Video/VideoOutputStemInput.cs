namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Identifies one video input for deterministic flat output naming.</summary>
public readonly record struct VideoOutputStemInput(string FileName, string RelativePath);
