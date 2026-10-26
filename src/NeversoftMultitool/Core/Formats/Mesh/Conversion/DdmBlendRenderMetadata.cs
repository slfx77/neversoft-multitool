using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record DdmBlendRenderMetadata(
    uint BlendMode,
    uint DrawOrder,
    string TextureName,
    byte DiffuseR,
    byte DiffuseG,
    byte DiffuseB,
    byte DiffuseA)
    : NativeRenderMetadata("ddm_blend")
{
    /// <summary>Raw DDM flags; the positional BlendMode name is retained for existing callers.</summary>
    public uint Flags => BlendMode;

    /// <summary>Companion texture-name index; the positional DrawOrder name never denotes ordering.</summary>
    public uint PsxTextureIndex => DrawOrder;

    /// <summary>The logical companion header's first word, distinct from DDM flags.</summary>
    internal uint? PsxTextureFlags { get; init; }
    /// <summary>The original DDS encoding's proven alpha class, not a decoded-pixel scan.</summary>
    internal byte? SourceAlphaBits { get; init; }
    /// <summary>Source state after the companion and DDM overrides, including explicit unknown.</summary>
    internal DdmSourceAlphaMode SourceAlphaMode { get; init; }
    /// <summary>Original decoded texture pixels before any portable additive approximation.</summary>
    internal byte[]? OriginalTexturePng { get; init; }
    /// <summary>The unmodified encoded base texture, retaining its authored mip chain.</summary>
    internal byte[]? OriginalTextureDds { get; init; }
    internal DdmTextureSourceState? TextureState { get; init; }
    internal bool TextureDeclarationUnresolved { get; init; }
    /// <summary>Authored sphere center in original DDM coordinates; placement is applied by the scene instance.</summary>
    internal Vector3 SourceSphereCenter { get; init; }
    internal float SourceSphereRadius { get; init; }
    internal Vector3 LocalSphereCenter => new(-SourceSphereCenter.X, -SourceSphereCenter.Y, SourceSphereCenter.Z);
    /// <summary>Known portable lowering loss, independent of native admission.</summary>
    internal string? PortableApproximation { get; init; }
}
