namespace NeversoftMultitool.CLI;

internal sealed record N64SoundToolsInputSources(
    byte[] PointerData,
    byte[] WaveData,
    string PointerSource,
    string WaveSource);
