namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record RwGsAlphaRenderMetadata(
    byte GsAlpha,
    byte GsAlphaFix,
    bool IsAdditive,
    bool IsSubtractive,
    bool IsBlend,
    string? TextureName)
    : NativeRenderMetadata("rw_gs_alpha")
{
    /// <summary>The selected THPS3 roster outfit supplies this material's diffuse factor.</summary>
    public bool HasSkaterColorOverride { get; init; }
}
