using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletResource(
    int Index,
    int DescriptorOffset,
    string Name,
    sbyte Kind,
    sbyte Extra,
    int? PayloadOffset,
    int PayloadLength,
    int Width,
    int Height,
    string? PayloadSha256,
    [property: JsonIgnore] byte[]? Png,
    [property: JsonIgnore] byte[]? Pixels);
