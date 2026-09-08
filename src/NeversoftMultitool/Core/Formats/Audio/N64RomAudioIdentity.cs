namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record N64RomAudioIdentity(
    string RomSha256,
    int RomLength,
    N64SoundToolsRuntimeProfile RuntimeProfile,
    string PointerSource,
    string WaveSource,
    string FxSource);
