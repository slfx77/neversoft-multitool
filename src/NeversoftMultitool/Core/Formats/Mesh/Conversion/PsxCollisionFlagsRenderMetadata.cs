namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Preserves one PSX collision primitive's raw collision classification and
///     the game reading (<see cref="Dialect" />) its class is derived under.
///     Generic is the reading every PS1-era engine shares; THPS is chosen only
///     when the source is a proven THPS PS1 park.
/// </summary>
public sealed record PsxCollisionFlagsRenderMetadata(
    ushort CollisionFlags,
    bool LoaderInvisible,
    PsxCollisionDialect Dialect = PsxCollisionDialect.Generic)
    : NativeRenderMetadata("psx_collision_flags")
{
    /// <summary>The overlay class of these flags under <see cref="Dialect" />.</summary>
    public PsxCollisionClass Class => PsxCollisionClassifier.Classify(CollisionFlags, Dialect);
}
