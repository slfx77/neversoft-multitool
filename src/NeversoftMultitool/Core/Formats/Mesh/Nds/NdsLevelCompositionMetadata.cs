using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     Binds a composited DS document to the exact model-set id that produced it.
///     Optional companions use this immutable identity rather than trusting a
///     caller to keep an otherwise indistinguishable level document and source
///     entry paired correctly.
/// </summary>
public sealed record NdsLevelCompositionMetadata(uint SetId)
    : NativeRenderMetadata("nds_level_composition");
