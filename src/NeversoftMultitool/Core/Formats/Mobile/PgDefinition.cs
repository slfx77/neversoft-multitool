namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgDefinition(
    int Index,
    int Offset,
    byte Flags,
    bool Placeholder,
    byte[] RawBytes,
    byte[] Color,
    int SlopeRun,
    int SlopeRise,
    IReadOnlyList<PgPoint> Points);
