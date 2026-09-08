namespace NeversoftMultitool.Core.Formats.Mobile;

internal sealed record P8PoseDraw(
    int X,
    int Y,
    int Width,
    int Height,
    P8BodyCell Cell,
    int Turn,
    int ZeroColor,
    bool ZeroTransparent);
