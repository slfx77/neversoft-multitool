namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneRenderProfile(
    int Width,
    int Height,
    int Projection,
    string PointChainMode,
    string TriangleApi = "javax/microedition/lcdui/Graphics",
    bool ClipColoredRectangleX = false,
    bool RepairColoredRectangles = false);
