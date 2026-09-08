namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgPlacement(
    int Index,
    int Offset,
    int End,
    byte Flags,
    int Definition,
    int DefinitionOffset,
    int RawX24,
    int RawY24,
    int X,
    int Y,
    int? ExtentX,
    int? ExtentY,
    byte[] RawBytes)
{
    public bool Hidden => (Flags & 64) != 0;
}
