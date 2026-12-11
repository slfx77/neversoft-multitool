using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Original GX state for the level materials, before portable material conversion.</summary>
internal sealed record NdsLevelNativeSource(uint SetId) : ModelNativeSource(ModelSourceKind.NdsLevel)
{
    internal Dictionary<int, NdsLevelSurface> Surfaces { get; } = [];
    internal int DisplayListCount { get; set; }
    internal NdsCollisionFile? Collision { get; private set; }
    internal Bounds3? ParkBounds { get; private set; }

    internal void SetCollision(NdsCollisionFile? collision, CancellationToken token)
    {
        ParkBounds = collision is null ? null : NdsCollisionWriter.MeasureSurfaceBounds(collision, token);
        Collision = collision;
    }
}

internal readonly record struct NdsLevelSurface(NdsMaterialKey Material, bool UsesUnresolvedVertexState,
    int? DisplayListIndex = null);
