using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record RenderWareDffNativeSource(
    RwDffClump Clump,
    MeshNamedTextureResolver? TextureProvider)
    : ModelNativeSource(ModelSourceKind.RenderWareDff)
{
    /// <summary>Gets independently owned original GS raster components, separate from compatibility PNG normalization.</summary>
    internal IReadOnlyList<RwPs2NativeTexture> NativeTextures { get; init; } = [];

    /// <summary>Gets the raw dictionary capability failure without changing compatibility conversion.</summary>
    internal string? NativeTextureUnsupportedReason { get; init; }

    /// <summary>The actual imported clips, used to admit source-complete native tracks and retain authored duration.</summary>
    internal IReadOnlyList<(string Name, SkaAnimation Animation)> SkaAnimations { get; init; } = [];
}
