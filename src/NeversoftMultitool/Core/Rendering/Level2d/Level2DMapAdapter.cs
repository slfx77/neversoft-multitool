using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Maps;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Projects one completed level picture and its lazy alternatives into shared map presentation.</summary>
/// <remarks>
///     The caller retains the source lease and rendered buffer until presentation retires. This adapter performs
///     no decoding, resampling, coordinate conversion, or export naming. Each occurrence and layer identify a
///     separate pixel frame because independently rendered art and collision pictures may not be aligned.
/// </remarks>
internal static class Level2DMapAdapter
{
    private const string ExclusiveGroupId = "nmt.level2d.presentation";

    /// <summary>Creates an ordered exclusive layer document containing only the selected layer's completed raster.</summary>
    /// <param name="domain">The exact existing inspection binding, retained without replacement.</param>
    /// <param name="entryOccurrenceId">A stable entry-occurrence identity, independent of layer and display name.</param>
    /// <param name="availableLayers">The source's supported layer order; alternatives remain lazy and empty.</param>
    /// <param name="selectedLayer">The supported layer represented by <paramref name="render" />.</param>
    /// <param name="render">The existing top-left-origin, row-major RGBA8 picture, or null when this layer has no image.</param>
    /// <param name="overlay">Optional source-owned vectors independently toggled over the active raster.</param>
    /// <returns>A pixel-coordinate document with the exact supplied domain and initially selected alternative.</returns>
    /// <exception cref="ArgumentNullException">The domain or layer list is null.</exception>
    /// <exception cref="ArgumentException">The occurrence is blank, layers repeat, the selection is absent, or pixels are malformed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A layer, dimension, or shared presentation budget is invalid.</exception>
    /// <remarks>
    ///     A null render retains the layer choices without adding a raster. Its unit navigation rectangle is
    ///     provisional UI extent, not claimed image dimensions. The caller reports that no image is available.
    ///     The caller uses the existing
    ///     source token and rejects stale work before installing the document. Replacements may preserve numeric
    ///     pan and zoom only with this same domain, occurrence, and layer. The caller may retain separate views for
    ///     revisiting layers; no alignment between alternatives or three-dimensional world mapping is inferred.
    /// </remarks>
    public static MapDocument CreateDocument(InspectionDomain domain, string entryOccurrenceId,
        IReadOnlyList<Level2DLayer> availableLayers, Level2DLayer selectedLayer, Level2DRender? render,
        MapLayer? overlay = null)
    {
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryOccurrenceId);
        ArgumentNullException.ThrowIfNull(availableLayers);
        var selectedId = GetLayerId(selectedLayer);
        var bounds = render is { } image
            ? new MapRectangle(0, 0, image.Width, image.Height)
            : new MapRectangle(0, 0, 1, 1);
        var raster = render is { } pixels
            ? new MapRaster(new DecodedImage(pixels.Width, pixels.Height, pixels.Rgba), bounds)
            : null;
        var layers = CreateLayers(availableLayers, selectedLayer, raster, null, overlay);
        return new MapDocument(domain, new MapCoordinateSpace(entryOccurrenceId, selectedId, "Pixel"), bounds, layers);
    }

    /// <summary>Describes a lazy regional layer without rendering or allocating its whole picture.</summary>
    /// <param name="domain">The existing exact source-generation inspection binding.</param>
    /// <param name="entryOccurrenceId">The current entry occurrence, independent of captions.</param>
    /// <param name="availableLayers">Supported alternatives in their original display order.</param>
    /// <param name="selectedLayer">The layer whose original pixel extent is described.</param>
    /// <param name="tileSource">The retained regional producer; the caller drains it before releasing source inputs.</param>
    /// <param name="width">Original image width in pixels, without alignment padding.</param>
    /// <param name="height">Original image height in pixels, without alignment padding.</param>
    /// <param name="overlay">Optional source-owned vectors independently toggled over the active raster.</param>
    /// <returns>A native map document with one initially visible tiled layer and unchanged lazy alternatives.</returns>
    /// <exception cref="ArgumentNullException">A required domain, layer list or producer is null.</exception>
    /// <exception cref="ArgumentException">The occurrence, layer list or selection is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The dimensions or a layer identity is invalid.</exception>
    /// <remarks>Each layer keeps its own pixel coordinate frame. No alignment between art, diagnostics or 3D is inferred.
    /// Edge tiles retain their full pixel density; the document navigation bounds remain the original image extent.</remarks>
    public static MapDocument CreateTiledDocument(InspectionDomain domain, string entryOccurrenceId,
        IReadOnlyList<Level2DLayer> availableLayers, Level2DLayer selectedLayer, IMapRasterTileSource tileSource,
        int width, int height, MapLayer? overlay = null)
    {
        ArgumentNullException.ThrowIfNull(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryOccurrenceId);
        ArgumentNullException.ThrowIfNull(availableLayers);
        ArgumentNullException.ThrowIfNull(tileSource);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var selectedId = GetLayerId(selectedLayer);
        var bounds = new MapRectangle(0, 0, width, height);
        var layers = CreateLayers(availableLayers, selectedLayer, null, tileSource, overlay);
        return new MapDocument(domain, new MapCoordinateSpace(entryOccurrenceId, selectedId, "Pixel"), bounds, layers);
    }

    /// <summary>Shares the original exclusive-layer choices between completed images and regional producers.</summary>
    /// <param name="availableLayers">Original supported alternatives, never reordered.</param>
    /// <param name="selectedLayer">The original selected kind, used for invalid-selection diagnostics.</param>
    /// <param name="raster">One already completed borrowed picture, or null for lazy tiles.</param>
    /// <param name="tileSource">The selected layer's producer, or null for a completed picture.</param>
    /// <param name="overlay">Optional source-owned vectors rendered atop the selected picture.</param>
    /// <returns>The original exclusive alternatives with only the selected presentation populated.</returns>
    /// <exception cref="ArgumentException">The selected layer is not available.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An alternative layer is undefined.</exception>
    private static MapLayer[] CreateLayers(IReadOnlyList<Level2DLayer> availableLayers, Level2DLayer selectedLayer,
        MapRaster? raster, IMapRasterTileSource? tileSource, MapLayer? overlay)
    {
        var selectedId = GetLayerId(selectedLayer);
        var layers = new MapLayer[availableLayers.Count + (overlay is null ? 0 : 1)];
        var hasSelection = false;
        for (var index = 0; index < availableLayers.Count; index++)
        {
            var layer = availableLayers[index];
            var id = GetLayerId(layer);
            var selected = string.Equals(id, selectedId, StringComparison.Ordinal);
            hasSelection |= selected;
            layers[index] = new MapLayer(id, Level2DViewPolicy.LayerLabel(layer),
                selected && raster is not null ? [raster] : Array.Empty<MapRaster>(), Array.Empty<MapShape>(), visible: selected)
            {
                ExclusiveGroupId = ExclusiveGroupId,
                TileSource = selected ? tileSource : null
            };
        }

        if (!hasSelection)
        {
            throw new ArgumentException("The selected layer is not available in this source.", nameof(selectedLayer));
        }

        if (overlay is not null)
        {
            layers[^1] = overlay;
        }

        return layers;
    }

    /// <summary>Gets an invariant layer identity that does not depend on captions or enum ordinals.</summary>
    /// <param name="layer">One supported level picture kind.</param>
    /// <returns>The stable identity used by shared layer selection.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The layer is not a defined picture kind.</exception>
    public static string GetLayerId(Level2DLayer layer)
    {
        return layer switch
        {
            Level2DLayer.Art => "nmt.level2d.art",
            Level2DLayer.CollisionHeightfield => "nmt.level2d.collision",
            Level2DLayer.CollisionOverArt => "nmt.level2d.collision-over-art",
            Level2DLayer.CollisionDiagnostic => "nmt.level2d.collision-diagnostic",
            _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "The level picture kind is not supported.")
        };
    }

    /// <summary>Resolves a shared layer request without treating a display label as an identity.</summary>
    /// <param name="layerId">The invariant requested identity; null and foreign identities are rejected.</param>
    /// <param name="layer">The matching kind when this method returns true; otherwise its default value.</param>
    /// <returns>True only for an identity produced by <see cref="GetLayerId" />.</returns>
    /// <remarks>The caller also verifies that the current source supports the returned kind.</remarks>
    public static bool TryGetLayer(string? layerId, out Level2DLayer layer)
    {
        switch (layerId)
        {
            case "nmt.level2d.art":
                layer = Level2DLayer.Art;
                return true;
            case "nmt.level2d.collision":
                layer = Level2DLayer.CollisionHeightfield;
                return true;
            case "nmt.level2d.collision-over-art":
                layer = Level2DLayer.CollisionOverArt;
                return true;
            case "nmt.level2d.collision-diagnostic":
                layer = Level2DLayer.CollisionDiagnostic;
                return true;
            default:
                layer = default;
                return false;
        }
    }
}
