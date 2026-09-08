using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     One caller-selected skeleton for an Xbox/PC/GameCube/X360/PS3 mesh entry. The
///     source is fully parsed before publication so preview and batch workers
///     never retain a file/archive handle.
/// </summary>
internal sealed record XbxSkeletonSelection(
    string DisplayLabel,
    Ps2Skeleton Skeleton,
    string SourceEntryName,
    bool IsExactThawXen,
    bool IsExactLaterXen = false,
    bool IsExactLaterPs3 = false,
    bool IsAuthoredPspCut = false);
