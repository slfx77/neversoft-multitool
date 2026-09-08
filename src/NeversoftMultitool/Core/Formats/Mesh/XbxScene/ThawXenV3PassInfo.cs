using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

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
