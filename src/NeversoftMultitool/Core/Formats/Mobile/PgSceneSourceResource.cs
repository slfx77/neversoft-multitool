namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneSourceResource(
    int ResourceId,
    string Archive,
    long ArchiveOffset,
    int Length,
    string Sha256);
