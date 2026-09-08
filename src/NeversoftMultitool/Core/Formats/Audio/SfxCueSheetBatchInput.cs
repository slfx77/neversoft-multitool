namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>One owned SFX sheet presented to the bank batch exporter.</summary>
internal readonly record struct SfxCueSheetBatchInput(
    string FileName,
    string RelativePath,
    byte[] Data);
