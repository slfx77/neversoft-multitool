namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneCamera(int X, int Y)
{
    internal const int CoordinateLimit = 1_000_000;
}
