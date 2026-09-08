namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8PoseKey(
    int Index,
    int Offset,
    int Pose,
    int Phase,
    string SelectorsHex,
    IReadOnlyList<P8PoseSelector> Selectors);
