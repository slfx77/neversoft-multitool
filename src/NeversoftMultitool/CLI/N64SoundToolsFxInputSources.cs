using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

internal sealed record N64SoundToolsFxInputSources(
    byte[] FxBankData,
    byte[] PointerData,
    string FxBankSource,
    string PointerSource,
    string PointerBindingBasis,
    N64SoundToolsFxBank FxBank,
    N64SoundToolsPointerBank PointerBank);
