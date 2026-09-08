using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyResource(
    int ResourceId,
    string? Archive,
    long? ArchiveOffset,
    int Length,
    string Sha256,
    [property: JsonIgnore] byte[] Bytes);
