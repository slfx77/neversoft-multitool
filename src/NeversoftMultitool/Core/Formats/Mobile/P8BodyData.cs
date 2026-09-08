namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8BodyData(
    int ResourceBase,
    IReadOnlyList<P8BodyGroup> Groups,
    IReadOnlyList<P8BodyComponent> Components,
    IReadOnlyList<P8BodyAtlas> Atlases);
