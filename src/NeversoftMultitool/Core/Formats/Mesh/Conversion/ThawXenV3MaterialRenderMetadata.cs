using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Exact, metadata-only retention of the bounded header and active-pass
///     fields from one THAW Xbox 360 v3 material. Raw fields remain explicitly
///     named so they cannot be confused with the legacy Xbox/PC semantics carried by
///     <see cref="XbxMaterialRenderMetadata" />.
/// </summary>
public sealed record ThawXenV3MaterialRenderMetadata(
    uint Checksum,
    byte Version,
    byte HeaderSize,
    uint RawNameLikeWord,
    uint RawHeaderWord,
    uint RawAlphaWord,
    uint RawWord2C,
    IReadOnlyList<ThawXenV3PassRenderMetadata> Passes)
    : NativeRenderMetadata("thaw_xen_v3_material")
{
    public int SourcePassCount => Passes.Count;
    public int ProjectedPassCount => Passes.Count(static pass => pass.Projected);
    public int AuxiliaryPassCount => Passes.Count - ProjectedPassCount;
    public byte DoubleSidedByte => (byte)(RawHeaderWord >> 16);
    public byte RawCutoffByte => (byte)(RawAlphaWord >> 24);

    /// <summary>Nonzero-state metadata only; never a rendered numeric cutoff.</summary>
    public bool CutoffEnabled => RawCutoffByte != 0;

    public static ThawXenV3MaterialRenderMetadata From(
        uint checksum,
        ThawXenV3MaterialInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return new ThawXenV3MaterialRenderMetadata(
            checksum,
            source.Version,
            source.HeaderSize,
            source.RawNameLikeWord,
            source.RawHeaderWord,
            source.RawAlphaWord,
            source.RawWord2C,
            source.SourcePasses.Select(static pass => new ThawXenV3PassRenderMetadata(
                pass.SourceIndex,
                pass.Role,
                pass.RawFlags,
                pass.TextureChecksum,
                pass.ColorXBits,
                pass.ColorYBits,
                pass.ColorZBits,
                pass.ColorWBits,
                pass.RawBlendWord,
                pass.RawAddressingWord,
                pass.IsColorPass)).ToArray());
    }
}
