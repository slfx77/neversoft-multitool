using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record Thps4Ps2CollisionComponent(
    string OwnerName,
    string CompanionName,
    bool IsDictionary,
    ColScene Scene,
    int MatchedRenderObjects)
{
    internal required Ps2GeomScene RenderScene { get; init; }
}
