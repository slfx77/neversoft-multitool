using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Source-order GameCube position arrays. Static display lists index the
///     scene-wide float pool; skinned display lists index the corresponding
///     object's signed-16 position list.
/// </summary>
public sealed class NgcScenePositionPools
{
    public required Vector3[] StaticPositions { get; init; }

    public required NgcSceneObjectPositionPool[] Objects { get; init; }
}
