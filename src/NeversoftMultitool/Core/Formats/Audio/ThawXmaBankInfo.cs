namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record ThawXmaBankInfo(
    int IndexSize,
    long DataSize,
    IReadOnlyList<ThawXmaSampleInfo> Samples);
