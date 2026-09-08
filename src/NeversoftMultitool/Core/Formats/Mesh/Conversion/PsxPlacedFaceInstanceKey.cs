namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Placement-aware overlay key. A source face is deliberately insufficient:
///     the same bank object may be emitted at several transforms and overlap the
///     level at only one of them.
/// </summary>
internal readonly record struct PsxPlacedFaceInstanceKey(
    int ObjectIndex,
    int PlacementIndex,
    int FaceIndex);
