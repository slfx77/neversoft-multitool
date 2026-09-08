using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8BodyAtlas(
    int Plane,
    int Part,
    int Variant,
    int MetricOffset,
    int RotationCount,
    int CellCount,
    int Length,
    int Bend,
    int Extent,
    int ResourceId,
    int RecordOffset,
    int ImageOffset,
    int EncodedLength,
    int Width,
    int Height,
    int CellWidth,
    int PaletteZeroColor,
    bool PaletteZeroTransparent,
    string? FileName,
    string? RgbaSha256,
    IReadOnlyList<P8BodyRectangle> Rectangles,
    IReadOnlyList<P8BodyCell> Cells,
    [property: JsonIgnore] byte[] Pixels);
