using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record Thps4J2MeSprite(
    int Index,
    int X,
    int Y,
    int Width,
    int Height,
    int SourceX,
    [property: JsonIgnore] byte[] Pixels);
