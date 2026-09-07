using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Provenance for one manifest-owned THPS4 PS2 collision component. Editor
///     main geometry is a dictionary, not an instantiated custom-park world.
///     The separately rendered outer shell has its own non-dictionary record.
/// </summary>
public sealed record Thps4Ps2CollisionOverlayMetadata(
    string StructureName,
    string OwnerName,
    string CompanionName,
    bool IsDictionary,
    int MatchedRenderObjects)
    : NativeRenderMetadata("thps4_ps2_collision_overlay");

internal sealed record Thps4Ps2CollisionComponent(
    string OwnerName,
    string CompanionName,
    bool IsDictionary,
    ColScene Scene,
    int MatchedRenderObjects)
{
    internal required Ps2GeomScene RenderScene { get; init; }
}
