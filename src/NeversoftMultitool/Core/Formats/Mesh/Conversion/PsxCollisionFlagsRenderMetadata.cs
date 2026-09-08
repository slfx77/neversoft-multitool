namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preserves one PSX collision primitive's raw collision classification.</summary>
public sealed record PsxCollisionFlagsRenderMetadata(
    ushort CollisionFlags,
    bool LoaderInvisible)
    : NativeRenderMetadata("psx_collision_flags");
