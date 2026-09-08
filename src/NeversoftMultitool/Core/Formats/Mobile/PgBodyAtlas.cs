using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyAtlas(
    int Part,
    int Variant,
    int MetricOffset,
    int Rotations,
    int CellCount,
    int Length,
    int Bend,
    int Extent,
    int Mirror,
    int RecordOffset,
    int ImageOffset,
    int EncodedLength,
    IReadOnlyList<int[]> Rectangles,
    IReadOnlyList<PgBodyCell> Cells,
    int Width,
    int Height,
    int Colors,
    string Mode,
    bool Transparent,
    string RgbaSha256,
    int CellWidth,
    [property: JsonIgnore] byte[] Pixels);
