namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8Placement(
    int Layer,
    int ResourceId,
    int Offset,
    int TypeId,
    int Identifier,
    int X,
    int Y,
    int Width,
    int Height);
