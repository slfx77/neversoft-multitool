using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneCachedSegment(
    int Index,
    PgSceneScreenPoint First,
    PgSceneScreenPoint Last,
    int Width,
    int Height,
    bool Generated,
    string? File,
    string RgbaSha256,
    [property: JsonIgnore] byte[] Pixels)
{
    public int DrawAnchor => 36;
    public byte[] PaletteZeroRgb => [255, 0, 255];
    public bool PaletteZeroTransparent => true;
}
