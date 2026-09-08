namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record N64RomAudioWaveSources(
    byte[] PointerData,
    byte[] WaveData,
    string PointerSource,
    string WaveSource);
