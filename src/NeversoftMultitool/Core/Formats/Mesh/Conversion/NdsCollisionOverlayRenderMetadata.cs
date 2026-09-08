namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves the DS collision world's exact source counts and version.</summary>
public sealed record NdsCollisionOverlayRenderMetadata(
    int Version,
    int VertexCount,
    int FaceCount,
    int EdgeCount)
    : NativeRenderMetadata("nds_collision_overlay");
