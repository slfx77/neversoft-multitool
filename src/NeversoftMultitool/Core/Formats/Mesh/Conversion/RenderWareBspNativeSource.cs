using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

public sealed record RenderWareBspNativeSource(
    RwBspWorld World,
    MeshNamedTextureResolver? TextureProvider)
    : ModelNativeSource(ModelSourceKind.RenderWareBsp)
{
    /// <summary>Prepares this world's source geometry for repeated sector submission, independently of raster support.</summary>
    internal RwBspDrawGeometry PrepareDrawGeometry(CancellationToken cancellationToken = default) =>
        RwBspDrawGeometry.Prepare(World, cancellationToken);

    /// <summary>All submitted batches in load order, shared by the editable document and native inspection scene.</summary>
    internal IReadOnlyList<RwBspMaterialBucket>? LoadedDraws { get; private init; }

    internal static bool IsFoundryLoad(string? levelPath, string? skyPath) => skyPath is null &&
        string.Equals(levelPath, "Levels/Foun/Foun.bsp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Retains the original sector submission only after manifest and full topology validation.</summary>
    internal RenderWareBspNativeSource PrepareStaticLoad(Thps3Ps2LevelManifest.Entry? entry, CancellationToken token)
    {
        if (Sky is not null || !IsFoundryLoad(entry?.LevelAssetPath, entry?.SkyAssetPath) ||
            World.StaticVisibility is not { } visibility) return this;
        try
        {
            return this with
            {
                LoadedDraws = PrepareDrawGeometry(token).OrderVisibleSectors(Enumerable.Range(0, visibility.SectorCount), token)
            };
        }
        catch (InvalidDataException)
        {
            // Preserve the legacy editor's usable sectors if a source draw stream cannot be matched in full.
            return this;
        }
    }

    /// <summary>The original dictionary for this world, decoded for native sampling only on request.</summary>
    internal RwPs2TextureDictionary? TextureDictionary { get; init; }

    /// <summary>The separately authored sky world and its own texture namespace, when selected by the level script.</summary>
    internal RenderWareBspNativeSource? Sky { get; init; }
}
