namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     One active source slot from a THAW Xbox 360 v3 material. Projected means
///     that the pass belongs to the proven role-zero colour projection; it does
///     not claim portable blend semantics or that the exporter rendered it.
/// </summary>
public sealed record ThawXenV3PassRenderMetadata(
    int SourceIndex,
    uint Role,
    uint RawFlags,
    uint TextureChecksum,
    uint ColorXBits,
    uint ColorYBits,
    uint ColorZBits,
    uint ColorWBits,
    uint RawBlendWord,
    uint RawAddressingWord,
    bool Projected);
