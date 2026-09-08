namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8AssemblyResource(
    int Id,
    string Kind,
    string Archive,
    long ArchiveOffset,
    int EncodedLength,
    string Sha256);
