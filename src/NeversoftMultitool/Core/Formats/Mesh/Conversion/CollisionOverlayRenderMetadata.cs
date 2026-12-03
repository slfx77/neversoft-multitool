using NeversoftMultitool.Core.Formats.Collision;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Records the exact collision source composed into a render document.</summary>
public sealed record CollisionOverlayRenderMetadata(
    string CompanionName,
    int ObjectCount,
    int TriangleCount)
    : NativeRenderMetadata("collision-overlay")
{
    internal IReadOnlyList<HavokCollisionSphere> HavokSpheres { get; init; } = [];
    internal IReadOnlyList<HavokCollisionCapsule> HavokCapsules { get; init; } = [];
    internal float HavokShapeScale { get; init; } = 1f;
}
