namespace NeversoftMultitool.Core.Formats.Audio;

public readonly record struct N64CompiledSfxCueContextKey(
    string Source,
    string BankSha256,
    uint Alias);
