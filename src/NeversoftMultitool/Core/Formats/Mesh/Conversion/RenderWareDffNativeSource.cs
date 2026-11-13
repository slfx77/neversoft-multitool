using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record RenderWareDffNativeSource(
    RwDffClump Clump,
    MeshNamedTextureResolver? TextureProvider)
    : ModelNativeSource(ModelSourceKind.RenderWareDff)
{
    /// <summary>The actual imported clips, used to admit source-complete native tracks and retain authored duration.</summary>
    internal IReadOnlyList<(string Name, SkaAnimation Animation)> SkaAnimations { get; init; } = [];
}
