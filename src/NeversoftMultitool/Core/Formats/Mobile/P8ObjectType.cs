namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8ObjectType(
    int Layer,
    int Id,
    int Offset,
    bool Missing,
    int Flags,
    int Color,
    int Angle,
    int CapRun,
    int CapRise);
