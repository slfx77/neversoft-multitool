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

    /// <summary>Original rigid clumps and QB placements included by the selected park load, in node-array order.</summary>
    internal IReadOnlyList<Thps3Ps2ParkProp> StartupProps { get; init; } = [];

    /// <summary>The setup commands that supply the rigid clumps' ambient and directional lights.</summary>
    internal Thps3Ps2ParkLighting? StartupLighting { get; init; }

    internal static bool IsFoundryLoad(string? levelPath, string? skyPath) => skyPath is null &&
        string.Equals(levelPath, "Levels/Foun/Foun.bsp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Retains the original sector submission only after manifest and full topology validation.</summary>
    internal RenderWareBspNativeSource PrepareStaticLoad(Thps3Ps2LevelManifest.Entry? entry, CancellationToken token)
    {
        // The load script identifies the main world even when it also installs a separate sky.
        // A static sector chain and the ordinary material pipeline make the initial full-world
        // submission reproducible. Dynamic sector selection still uses compatibility geometry.
        if (entry is null || World.StaticVisibility is not { } visibility ||
            World.Sections.Any(sector => !sector.UsesDefaultMaterialPipeline))
        {
            return this;
        }
        try
        {
            return this with
            {
                LoadedDraws = PrepareDrawGeometry(token).OrderVisibleSectors(PresentSectors(visibility.SectorCount), token)
            };
        }
        catch (InvalidDataException)
        {
            // Preserve the legacy editor's usable sectors if a source draw stream cannot be matched in full.
            return this;
        }
    }

    /// <summary>The sectors that the level's nodes keep out when it starts, by their index in the world.</summary>
    internal IReadOnlySet<int> AbsentSectors { get; init; } = new HashSet<int>();

    /// <summary>Of the sectors below a count, the indices of those that are there when the level starts, in their order.</summary>
    /// <param name="count">The count.</param>
    internal IEnumerable<int> PresentSectors(int count) => Enumerable.Range(0, count).Where(sector => !AbsentSectors.Contains(sector));

    /// <summary>The original dictionary for this world, decoded for native sampling only on request.</summary>
    internal RwPs2TextureDictionary? TextureDictionary { get; init; }

    /// <summary>The separately authored sky world and its own texture namespace, when selected by the level script.</summary>
    internal RenderWareBspNativeSource? Sky { get; init; }
}
