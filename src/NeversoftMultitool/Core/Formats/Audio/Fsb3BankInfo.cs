namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record Fsb3BankInfo(
    uint Version,
    uint Flags,
    int SampleHeaderSize,
    int HeaderPaddingBytes,
    long DataOffset,
    long DataSize,
    IReadOnlyList<Fsb3SampleInfo> Samples);
