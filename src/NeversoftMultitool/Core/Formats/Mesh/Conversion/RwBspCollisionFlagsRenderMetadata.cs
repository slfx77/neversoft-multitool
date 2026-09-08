namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves the source u16 flags for one THPS3 collision primitive.</summary>
public sealed record RwBspCollisionFlagsRenderMetadata(ushort CollisionFlags)
    : NativeRenderMetadata("rw_bsp_collision_flags");
