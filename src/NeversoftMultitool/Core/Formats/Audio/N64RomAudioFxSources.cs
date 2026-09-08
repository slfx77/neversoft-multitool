namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record N64RomAudioFxSources(
    byte[] FxBankData,
    byte[] PointerData,
    string FxBankSource,
    string PointerSource,
    N64SoundToolsFxBank FxBank,
    N64SoundToolsPointerBank PointerBank);
