using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record NgcCollisionPositionBinding(
    NgcCollisionPositionPoolKind PoolKind,
    Vector3[] Positions,
    int RenderableTriangleCount);
