namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record Ps2GsRenderMetadata(
    ulong? Alpha,
    ulong? Test,
    ulong? Tex0,
    ulong? Tex1,
    ulong? Texa,
    ulong? Clamp,
    uint? TextureChecksum,
    uint? GroupChecksum,
    int? AlphaRef,
    string? Source,
    ulong? Frame = null)
    : NativeRenderMetadata("ps2_gs")
{
    /// <summary>Original mip address state, retained only when its register was observed.</summary>
    public ulong? MipTbp1 { get; init; }
    /// <summary>Original mip address state for levels four through six.</summary>
    public ulong? MipTbp2 { get; init; }
    /// <summary>Observed PRIM where the audited emission preserves it; unresolved VU rewrites leave this null.</summary>
    public ulong? Prim { get; init; }
    /// <summary>Original complete draw-tag PRE value before runtime-dependent VU rewrites; not effective GS PRIM.</summary>
    public ulong? DrawPrimTemplate { get; init; }
    /// <summary>Exact slot-60 template's single-sided dispatch flag; null for other or ambiguous draw layouts.</summary>
    public bool? DrawSingleSided { get; init; }
    /// <summary>Observed PRMODECONT; null leaves the primitive attribute source unresolved.</summary>
    public ulong? Prmodecont { get; init; }
    /// <summary>Observed PRMODE attributes, used only under an observed PRMODECONT selection.</summary>
    public ulong? Prmode { get; init; }
    /// <summary>Observed context-one depth buffer state; null does not imply depth writes.</summary>
    public ulong? Zbuf { get; init; }
    internal ulong? Dimx { get; init; }
    internal ulong? Dthe { get; init; }
    internal ulong? Fba { get; init; }
}
