namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Records the exact collision source composed into a render document.</summary>
public sealed record CollisionOverlayRenderMetadata(
    string CompanionName,
    int ObjectCount,
    int TriangleCount)
    : NativeRenderMetadata("collision-overlay");
