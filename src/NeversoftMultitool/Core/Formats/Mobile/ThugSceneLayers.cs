namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugSceneLayers(
    byte[] Tiles,
    byte[] Backdrop,
    byte[] Objects,
    byte[] Composite,
    IReadOnlyList<ThugObjectPose> Poses,
    IReadOnlyList<int> DrawOrder);
