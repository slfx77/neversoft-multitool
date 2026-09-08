namespace NeversoftMultitool.Core.Formats.Mobile;

internal sealed record PgPoseDraw(
    int X,
    int Y,
    int Width,
    int Height,
    PgBodyCell Cell,
    int Turn,
    bool Mirror,
    int ZeroColor,
    bool ZeroTransparent);
