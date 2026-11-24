using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record RwGeometryTextures(string NamePrefix, MeshNamedTextureResolver Resolve,
    RwPs2TextureDictionary Original, IReadOnlyDictionary<string, byte[]> Replacements)
{
    internal Vector4? SkaterColor { get; init; }
    // SLUS-20013 1119AC..1119D0 skips materials with a nonzero fourth AF01 pass-header byte.
    internal Vector4? ColorOverride(RwMaterial material) => material.NeversoftMaterial?.PassHeader3 == 0 ? SkaterColor : null;
}

public sealed record RenderWareDffNativeSource(
    RwDffClump Clump,
    MeshNamedTextureResolver? TextureProvider)
    : ModelNativeSource(ModelSourceKind.RenderWareDff)
{
    /// <summary>Per-geometry dictionary ownership when a selected outfit combines several original clumps.</summary>
    internal IReadOnlyList<RwGeometryTextures>? GeometryTextures { get; init; }
    /// <summary>Uniform scale applied to the assembled gameplay actor, outside its animated bone palette.</summary>
    internal float ModelScale { get; init; } = 1;

    /// <summary>Gets independently owned original GS raster components, separate from compatibility PNG normalization.</summary>
    internal IReadOnlyList<RwPs2NativeTexture> NativeTextures { get; init; } = [];

    /// <summary>Gets the raw dictionary capability failure without changing compatibility conversion.</summary>
    internal string? NativeTextureUnsupportedReason { get; init; }

    /// <summary>The actual imported clips, used to admit source-complete native tracks and retain authored duration.</summary>
    internal IReadOnlyList<(string Name, SkaAnimation Animation)> SkaAnimations { get; init; } = [];
}
