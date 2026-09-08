using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8BodyCell(
    int Index,
    int Width,
    int Height,
    string FileName,
    string RgbaSha256,
    IReadOnlyList<P8BodyOrientation> Orientations,
    [property: JsonIgnore] byte[] Pixels);
