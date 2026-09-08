using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugSprite(
    int Index,
    int Width,
    int Height,
    int OriginX,
    int OriginY,
    byte Source,
    int SourceX,
    int SourceY,
    int? PackedOffset,
    [property: JsonIgnore] byte[] Pixels);
