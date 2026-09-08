namespace NeversoftMultitool.Core.Formats.Audio;

public sealed record ThawXmaSampleInfo(
    int Index,
    uint NameHash,
    string Name,
    long DataOffset,
    int CompressedSize,
    int SampleRate,
    int Channels,
    ushort Flags)
{
    public bool HasResolvedName => !Name.StartsWith("0x", StringComparison.Ordinal);
}
