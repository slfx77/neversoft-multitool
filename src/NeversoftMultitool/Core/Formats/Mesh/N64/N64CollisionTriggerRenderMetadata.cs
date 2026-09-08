using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>
///     Preserves one N64 collision/trigger primitive's complete blob-B word.
///     The halves are repeated for consumers that need the proven function
///     class or the independent DISC render state without reinterpreting the
///     opaque remaining bits.
/// </summary>
public sealed record N64CollisionTriggerRenderMetadata(
    uint RawFlags,
    ushort CollisionTriggerFlags,
    ushort FaceFlags,
    bool LoaderInvisible)
    : NativeRenderMetadata("n64_collision_trigger_surface");
