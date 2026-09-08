namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>A VAB program slot: master volume plus its usable tones.</summary>
public sealed record VabProgram(byte MasterVolume, IReadOnlyList<VabTone> Tones);
