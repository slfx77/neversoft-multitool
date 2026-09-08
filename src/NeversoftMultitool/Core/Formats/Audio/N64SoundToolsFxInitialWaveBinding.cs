namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record N64SoundToolsFxInitialWaveBinding(
    int ComponentIndex,
    string Basis,
    int PrefixByteLength,
    int LocalWaveIndex,
    ushort PointerWaveIndex,
    N64SoundToolsWaveDescriptor PointerWaveDescriptor);
