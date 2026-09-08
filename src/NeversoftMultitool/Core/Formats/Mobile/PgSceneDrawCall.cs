using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneDrawCall(
    int Layer,
    int Placement,
    string Kind,
    PgSceneClip Clip,
    int X,
    int Y,
    int Width,
    int Height,
    byte[] Color,
    PgSceneImageReference? Source,
    IReadOnlyList<PgSceneScreenPoint> Points,
    [property: JsonIgnore] PgSceneImage? Image)
{
    public string? Api { get; init; }
}
