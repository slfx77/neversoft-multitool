namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Authored GE draw state, separate from Xbox material semantics. Null
///     registers were not written by this asset; they are not hardware zeros.
/// </summary>
public sealed record PspGeMaterialInfo(
    uint? CullEnable,
    uint? TextureEnable,
    uint? AlphaBlendEnable,
    uint? AlphaTestEnable,
    uint? TextureFunction,
    uint? TextureFilter,
    uint? TextureWrap,
    uint? AlphaTest,
    uint? Blend,
    uint? BlendFixA,
    uint? BlendFixB,
    uint? MapMode = null,
    uint? MapLights = null,
    uint? CullMode = null,
    uint? TextureMode = null,
    uint? LightingEnable = null,
    // GE 57: raw RGB24 material specular color, not a computed lighting result.
    uint? MaterialSpecularColor = null,
    // GE 5B: raw 24-bit floating-point payload (IEEE float bits >> 8).
    // Retain bits, including unusual encodings, without inventing runtime policy.
    uint? MaterialSpecularExponentRaw = null)
{
    /// <summary>Raw GE C8 texture level mode and bias.</summary>
    public uint? TextureLevel { get; init; }
}
