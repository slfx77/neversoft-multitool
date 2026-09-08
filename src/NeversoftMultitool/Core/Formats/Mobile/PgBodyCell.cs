using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyCell(
    int Index,
    int Width,
    int Height,
    string RgbaSha256,
    [property: JsonIgnore] byte[] Pixels);
