namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Identifies one audio input for deterministic batch-output naming.</summary>
public readonly record struct AudioOutputStemInput(string FileName, string RelativePath);
