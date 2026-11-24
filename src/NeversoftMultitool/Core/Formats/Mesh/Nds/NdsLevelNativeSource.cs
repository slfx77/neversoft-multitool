using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Original GX state for the level materials, before portable material conversion.</summary>
internal sealed record NdsLevelNativeSource(uint SetId) : ModelNativeSource(ModelSourceKind.NdsLevel)
{
    internal Dictionary<int, NdsLevelSurface> Surfaces { get; } = [];
}

internal readonly record struct NdsLevelSurface(NdsMaterialKey Material, bool UsesUnresolvedVertexState);
