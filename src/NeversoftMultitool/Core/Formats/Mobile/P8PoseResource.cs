using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseResource(
    int Id,
    string Kind,
    string? Archive,
    long? ArchiveOffset,
    int EncodedLength,
    string Sha256,
    string FileName,
    [property: JsonIgnore] byte[] Bytes);
