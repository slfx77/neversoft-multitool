using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record Thps4J2meSprite(
    int Index,
    int X,
    int Y,
    int Width,
    int Height,
    int SourceX,
    [property: JsonIgnore] byte[] Pixels);
