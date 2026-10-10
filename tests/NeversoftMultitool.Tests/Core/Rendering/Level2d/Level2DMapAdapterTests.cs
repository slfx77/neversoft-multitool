using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Core.Inspection;
using Slfx77.Multitool.Core.Maps;

namespace NeversoftMultitool.Tests.Core.Rendering.Level2d;

/// <summary>Checks the portable map adapter's pixels, alternatives and exact source occurrence identities.</summary>
/// <remarks>Rendering and cancellation remain with the caller; absent images retain available layer choices.</remarks>
public sealed class Level2DMapAdapterTests
{
    private static readonly Level2DLayer[] AvailableLayers =
        [Level2DLayer.Art, Level2DLayer.CollisionHeightfield, Level2DLayer.CollisionOverArt];
    private static readonly Level2DLayer[] AllLayers =
        [Level2DLayer.Art, Level2DLayer.CollisionHeightfield, Level2DLayer.CollisionOverArt, Level2DLayer.CollisionDiagnostic];
    private static readonly Level2DLayer[] RepeatedLayers = [Level2DLayer.Art, Level2DLayer.Art];

    /// <summary>An unavailable initial picture keeps alternative choices without inventing pixels or a world mapping.</summary>
    [Fact]
    public void AbsentRasterKeepsAlternativeChoices()
    {
        var domain = Domain(new object(), 3, new object());
        var document = Level2DMapAdapter.CreateDocument(domain, "entry", AvailableLayers, Level2DLayer.Art, null);
        Assert.Same(domain, document.Domain);
        Assert.Equal(AvailableLayers.Length, document.Layers.Count);
        Assert.All(document.Layers, layer => Assert.Empty(layer.Rasters));
        Assert.Equal(Level2DMapAdapter.GetLayerId(Level2DLayer.Art), Assert.Single(document.Layers, layer => layer.Visible).Id);
        Assert.False(document.Coordinates.HasWorldMapping);
    }

    /// <summary>Preserves original row order, RGB under zero alpha, dimensions and borrowed pixel ownership in pixel coordinates.</summary>
    [Fact]
    public void RasterBorrowsExactPixelsAndUsesUnscaledPixelBounds()
    {
        var pixels = Pixels();
        var domain = Domain(new object(), 7, new object());

        var document = Level2DMapAdapter.CreateDocument(domain, "archive!/levels/slot-4.lvl.gba", AvailableLayers,
            Level2DLayer.Art, new Level2DRender(2, 2, pixels));

        var layer = Assert.Single(document.Layers, candidate => candidate.Visible);
        var raster = Assert.Single(layer.Rasters);
        Assert.Equal(2, raster.Image.Width);
        Assert.Equal(2, raster.Image.Height);
        Assert.Equal(Pixels(), raster.Image.Pixels.ToArray());
        Assert.True(MemoryMarshal.TryGetArray(raster.Image.Pixels, out var storage));
        Assert.Same(pixels, storage.Array);
        Assert.Equal(0, storage.Offset);
        Assert.Equal(16, storage.Count);
        Assert.Equal(new MapRectangle(0, 0, 2, 2), raster.Bounds);
        Assert.Equal(raster.Bounds, document.Bounds);
        Assert.Equal("Pixel", document.Coordinates.Units);
        Assert.False(document.Coordinates.HasWorldMapping);
        Assert.Equal(Level2DMapAdapter.GetLayerId(Level2DLayer.Art), document.Coordinates.CellId);
        Assert.Same(domain, document.Domain);
        Assert.Equal(Pixels(), pixels);
    }

    /// <summary>Describes every exclusive alternative without retaining or requesting an unselected image.</summary>
    [Fact]
    public void AlternativesKeepOrderAndOnlySelectedImage()
    {
        var domain = Domain(new object(), 1, new object());
        var collisionPixels = new byte[12];
        collisionPixels.AsSpan().Fill(0x7B);
        var document = Level2DMapAdapter.CreateDocument(domain, "entry-occurrence", AvailableLayers,
            Level2DLayer.CollisionHeightfield, new Level2DRender(1, 3, collisionPixels));

        Assert.Equal(AvailableLayers.Length, document.Layers.Count);
        var group = document.Layers[0].ExclusiveGroupId;
        Assert.False(string.IsNullOrWhiteSpace(group));
        for (var index = 0; index < AvailableLayers.Length; index++)
        {
            var layer = document.Layers[index];
            Assert.True(Level2DMapAdapter.TryGetLayer(layer.Id, out var original));
            Assert.Equal(AvailableLayers[index], original);
            Assert.Equal(group, layer.ExclusiveGroupId);
            Assert.Empty(layer.Shapes);
            Assert.Empty(layer.Markers);
            Assert.Null(layer.TileSource);
            Assert.Null(layer.ViewRasterSource);
            if (original == Level2DLayer.CollisionHeightfield)
            {
                Assert.True(layer.Visible);
                var raster = Assert.Single(layer.Rasters);
                Assert.Equal(new MapRectangle(0, 0, 1, 3), raster.Bounds);
                Assert.True(MemoryMarshal.TryGetArray(raster.Image.Pixels, out var storage));
                Assert.Same(collisionPixels, storage.Array);
            }
            else
            {
                Assert.False(layer.Visible);
                Assert.Empty(layer.Rasters);
            }
        }
        Assert.Equal(new MapRectangle(0, 0, 1, 3), document.Bounds);
        Assert.Equal(Level2DMapAdapter.GetLayerId(Level2DLayer.CollisionHeightfield), document.Coordinates.CellId);
        var art = Level2DMapAdapter.CreateDocument(domain, "entry-occurrence", AvailableLayers,
            Level2DLayer.Art, new Level2DRender(2, 2, Pixels()));
        var refreshed = Level2DMapAdapter.CreateDocument(domain, "entry-occurrence", AvailableLayers,
            Level2DLayer.CollisionHeightfield, new Level2DRender(1, 3, collisionPixels));
        Assert.False(document.Coordinates.HasSameFrame(art.Coordinates));
        Assert.True(document.Coordinates.HasSameFrame(refreshed.Coordinates));
        Assert.False(document.Coordinates.HasWorldMapping);
    }

    /// <summary>Equal layer captions never merge source generations, original documents or repeated entry placements.</summary>
    [Fact]
    public void EqualCaptionsRetainExactDomainsAndOccurrenceIds()
    {
        var source = new object();
        var originalDocument = new object();
        var firstDomain = Domain(source, 4, originalDocument);
        var newerDomain = Domain(source, 5, originalDocument);
        var otherDomain = Domain(new object(), 4, new object());
        var render = new Level2DRender(2, 2, Pixels());
        var first = Level2DMapAdapter.CreateDocument(firstDomain, "archive!/0/duplicate.lvl.gba", AvailableLayers,
            Level2DLayer.Art, render);
        var newer = Level2DMapAdapter.CreateDocument(newerDomain, "archive!/0/duplicate.lvl.gba", AvailableLayers,
            Level2DLayer.Art, render);
        var repeated = Level2DMapAdapter.CreateDocument(firstDomain, "archive!/1/duplicate.lvl.gba", AvailableLayers,
            Level2DLayer.Art, render);
        var other = Level2DMapAdapter.CreateDocument(otherDomain, "archive!/0/duplicate.lvl.gba", AvailableLayers,
            Level2DLayer.Art, render);

        Assert.Equal(first.Layers[0].Label, newer.Layers[0].Label);
        Assert.Equal(first.Layers[0].Label, repeated.Layers[0].Label);
        Assert.Equal(first.Layers[0].Label, other.Layers[0].Label);
        Assert.Same(firstDomain, first.Domain);
        Assert.Same(newerDomain, newer.Domain);
        Assert.Same(firstDomain, repeated.Domain);
        Assert.Same(otherDomain, other.Domain);
        Assert.Same(source, first.Domain.SourceIdentity);
        Assert.Same(originalDocument, first.Domain.CatalogIdentity);
        Assert.Equal(4, first.Domain.SourceGeneration);
        Assert.Equal(5, newer.Domain.SourceGeneration);
        Assert.Equal("archive!/0/duplicate.lvl.gba", first.Coordinates.WorldId);
        Assert.Equal("archive!/1/duplicate.lvl.gba", repeated.Coordinates.WorldId);
        Assert.NotEqual(first.Coordinates.WorldId, repeated.Coordinates.WorldId);
        Assert.NotSame(first.Domain.SourceIdentity, other.Domain.SourceIdentity);
        Assert.NotSame(first.Domain.CatalogIdentity, other.Domain.CatalogIdentity);
    }

    /// <summary>Layer selection resolves invariant identifiers rather than user-visible captions or arbitrary strings.</summary>
    [Fact]
    public void LayerLookupPreservesOriginalAlternative()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in AllLayers)
        {
            var id = Level2DMapAdapter.GetLayerId(layer);
            Assert.True(ids.Add(id));
            Assert.True(Level2DMapAdapter.TryGetLayer(id, out var selected));
            Assert.Equal(layer, selected);
        }
        Assert.False(Level2DMapAdapter.TryGetLayer(null, out _));
        Assert.False(Level2DMapAdapter.TryGetLayer("Artwork", out _));
        Assert.False(Level2DMapAdapter.TryGetLayer("unrelated-layer", out _));
    }

    /// <summary>Rejects a mismatched or nonpositive raster instead of publishing a partial image.</summary>
    /// <param name="width">The completed producer's claimed pixel width.</param>
    /// <param name="height">The completed producer's claimed pixel height.</param>
    /// <param name="byteCount">The actual tiny RGBA payload length.</param>
    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(2, 2, 15)]
    [InlineData(2, 2, 17)]
    public void MalformedRasterCannotBecomeMapDocument(int width, int height, int byteCount)
    {
        var domain = Domain(new object(), 0, new object());
        var render = new Level2DRender(width, height, new byte[byteCount]);

        Assert.ThrowsAny<ArgumentException>(() => Level2DMapAdapter.CreateDocument(domain, "entry", AvailableLayers,
            Level2DLayer.Art, render));
    }

    /// <summary>Rejects unavailable selected layers and repeated alternative identities before a usable document exists.</summary>
    [Fact]
    public void InvalidAlternativeSetCannotPublishAmbiguousSelection()
    {
        var domain = Domain(new object(), 0, new object());
        var render = new Level2DRender(2, 2, Pixels());

        Assert.ThrowsAny<ArgumentException>(() => Level2DMapAdapter.CreateDocument(domain, "entry", AvailableLayers,
            Level2DLayer.CollisionDiagnostic, render));
        Assert.ThrowsAny<ArgumentException>(() => Level2DMapAdapter.CreateDocument(domain, "entry", RepeatedLayers,
            Level2DLayer.Art, render));
    }

    /// <summary>Authors a two-row image with distinct colors, partial alpha and nonzero RGB under zero alpha.</summary>
    /// <returns>A fresh producer-owned RGBA buffer whose row order is independently visible.</returns>
    private static byte[] Pixels() =>
    [
        255, 0, 0, 0, 0, 255, 0, 128,
        0, 0, 255, 255, 17, 31, 47, 64
    ];

    /// <summary>Creates a real Shared domain from explicit caller-owned source and document identity markers.</summary>
    /// <param name="source">The exact original source identity, independent of display names.</param>
    /// <param name="generation">The admitted source generation.</param>
    /// <param name="document">The original immutable document or catalog identity.</param>
    /// <returns>A one-occurrence domain retained by the map adapter without replacement.</returns>
    private static InspectionDomain Domain(object source, long generation, object document) =>
        new(source, generation, document, new object(), new object(), 1);
}
