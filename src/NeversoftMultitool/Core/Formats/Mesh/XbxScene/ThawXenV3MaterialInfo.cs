namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     Evidence-bounded source data retained from one THAW Xbox 360 v3
///     material record. Fields whose runtime meaning is not yet proved are
///     deliberately named by their raw role or byte offset and never drive the
///     legacy THUG2/THAW-PC renderer.
/// </summary>
public sealed record ThawXenV3MaterialInfo(
    byte Version,
    byte HeaderSize,
    uint RawNameLikeWord,
    uint RawHeaderWord,
    uint RawAlphaWord,
    uint RawWord2C,
    IReadOnlyList<ThawXenV3PassInfo> SourcePasses)
{
    public int SourcePassCount => SourcePasses.Count;
    public int ColorPassCount => SourcePasses.Count(static pass => pass.IsColorPass);
    public int AuxiliaryPassCount => SourcePasses.Count - ColorPassCount;
    public byte DoubleSidedByte => (byte)(RawHeaderWord >> 16);
    public byte RawCutoffByte => (byte)(RawAlphaWord >> 24);

    /// <summary>
    ///     Cross-platform agreement proves only whether this byte is zero. It
    ///     is not a portable alpha-test threshold and does not drive rendering.
    /// </summary>
    public bool CutoffEnabled => RawCutoffByte != 0;
}
