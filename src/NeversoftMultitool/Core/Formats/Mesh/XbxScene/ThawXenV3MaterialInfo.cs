using System.Numerics;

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

/// <summary>
///     One authored slot from the fixed six-slot v3 material arrays. Colour is
///     retained as raw IEEE-754 bits so even auxiliary GPU-role data survives
///     export without requiring those roles to have render semantics.
/// </summary>
public sealed record ThawXenV3PassInfo(
    int SourceIndex,
    uint RawFlags,
    uint TextureChecksum,
    uint ColorXBits,
    uint ColorYBits,
    uint ColorZBits,
    uint ColorWBits,
    uint RawBlendWord,
    uint RawAddressingWord)
{
    public uint Role => (RawFlags & 0x00030000u) >> 16;
    public bool IsColorPass => Role == 0;

    public Vector4 Color => new(
        BitConverter.UInt32BitsToSingle(ColorXBits),
        BitConverter.UInt32BitsToSingle(ColorYBits),
        BitConverter.UInt32BitsToSingle(ColorZBits),
        BitConverter.UInt32BitsToSingle(ColorWBits));
}
