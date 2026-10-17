using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Detection;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>
///     A Vicarious Visions GBA level as a picture: the authored isometric art the
///     cartridge composites from its own tiles, plus collision views where the
///     cartridge's collision decoder is available.
/// </summary>
/// <remarks>
///     The art layer runs no collision code and builds no mesh — it is
///     <see cref="GbaLevelImages.RenderColourSurface" /> alone, which is how the
///     level was authored and what the game actually draws.
/// </remarks>
public sealed class GbaLevel2DSource : ILevel2DRegionSource
{
    private static readonly Level2DLayer[] AllLayers =
        [Level2DLayer.Art, Level2DLayer.CollisionHeightfield, Level2DLayer.CollisionOverArt];

    private static readonly Level2DLayer[] ArtAndCollision =
        [Level2DLayer.Art, Level2DLayer.CollisionHeightfield];

    private readonly GbaLaterLevelArt.LaterLevel? _later;

    private readonly Lock _regionalArtGate = new();
    private GbaColourSurfaceRegion? _regionalArt;
    private readonly byte[] _rom;
    private readonly GbaThps3LevelArt.Thps3Level? _thps3;
    private readonly int _trueRecordOffset;

    private GbaLevel2DSource(
        byte[] rom, int trueRecordOffset, string displayName,
        GbaLaterLevelArt.LaterLevel? later = null,
        GbaThps3LevelArt.Thps3Level? thps3 = null)
    {
        _rom = rom;
        _trueRecordOffset = trueRecordOffset;
        DisplayName = displayName;
        _later = later;
        _thps3 = thps3;
    }

    public IReadOnlyList<Level2DLayer> Layers =>
        _thps3 != null || _later != null ? ArtAndCollision : AllLayers;

    public string DisplayName { get; }

    public Level2DRender? Render(Level2DLayer layer)
    {
        return layer switch
        {
            Level2DLayer.Art => RenderArt(),
            Level2DLayer.CollisionHeightfield => RenderCollision(),
            Level2DLayer.CollisionOverArt => RenderOverlay(),
            _ => null
        };
    }

    /// <summary>Exposes direct regional dimensions for THPS2 authored art without implying collision registration.</summary>
    /// <param name="layer">The exact requested presentation layer.</param>
    /// <param name="width">Original art width on success; zero for a full-image-only layer or family.</param>
    /// <param name="height">Original art height on success; zero for a full-image-only layer or family.</param>
    /// <returns>True only for the existing THPS2 art record with valid original dimensions.</returns>
    public bool TryGetLayerSize(Level2DLayer layer, out int width, out int height)
    {
        width = height = 0;
        return layer == Level2DLayer.Art && _later is null && _thps3 is null &&
            GbaLevelImages.TryGetColourSurfaceSize(_rom, ScanLevel(), out width, out height);
    }

    /// <summary>Composites only a requested THPS2 art rectangle into its final packed RGBA destination.</summary>
    /// <param name="layer">Authored art; all other layers retain their original full-image paths.</param>
    /// <param name="left">Nonnegative native pixel X, including requests wholly beyond the image.</param>
    /// <param name="top">Nonnegative native pixel Y.</param>
    /// <param name="width">Positive full requested row stride in pixels.</param>
    /// <param name="height">Positive full requested height in pixels.</param>
    /// <param name="destination">Exactly width times height times four borrowed writable bytes.</param>
    /// <param name="token">Cancels preparation, clearing and regional composition before publication.</param>
    /// <exception cref="ArgumentException">The layer is unsupported or the packed destination extent is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate or requested extent is invalid.</exception>
    /// <exception cref="InvalidDataException">Required palette or metatile metadata cannot be decoded.</exception>
    /// <exception cref="OperationCanceledException">The request or original source generation is canceled.</exception>
    /// <remarks>Only palette and compressed metatile-plane metadata are cached for this immutable source; the ROM
    /// is borrowed and no full RGBA image is prepared. Wholly outside regions clear without preparing metadata.
    /// THPS3, later games, collision and overlays retain fallback.</remarks>
    public void RenderRegion(Level2DLayer layer, int left, int top, int width, int height, Memory<byte> destination,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!TryGetLayerSize(layer, out var imageWidth, out var imageHeight))
        {
            throw new ArgumentException("The selected layer does not support direct regional rendering.", nameof(layer));
        }
        GbaColourSurfaceRegion.ValidateRegion(left, top, width, height, destination);
        if (left >= imageWidth || top >= imageHeight)
        {
            GbaColourSurfaceRegion.ClearDestination(destination, token);
            return;
        }
        GbaColourSurfaceRegion art;
        lock (_regionalArtGate)
        {
            token.ThrowIfCancellationRequested();
            art = _regionalArt ?? GbaLevelImages.PrepareColourRegions(_rom, ScanLevel(), token) ??
                throw new InvalidDataException("Required THPS2 regional art metadata could not be decoded.");
            token.ThrowIfCancellationRequested();
            _regionalArt = art;
        }
        art.RenderRegion(left, top, width, height, destination, token);
    }

    /// <summary>Whether a carved entry names a level this can render.</summary>
    public static bool Supports(string fileName)
    {
        return MeshTypeDetector.DetectByName(fileName).Kind == MeshFileKind.GbaLevel;
    }

    /// <summary>
    ///     Bind a carved <c>.lvl.gba</c> record to the ROM it came from, or null when
    ///     the record does not belong to that ROM.
    /// </summary>
    /// <remarks>
    ///     The record's ROM offset is recovered by content, the same way
    ///     <c>MeshModelParser.ParseGbaLevel</c> does it. Note
    ///     <see cref="GbaLevelCarver.FindRecordOffset" /> returns the FIRST match: it
    ///     does not prove the record occurs only once, and this does not claim it does.
    /// </remarks>
    public static GbaLevel2DSource? TryCreate(byte[] record, byte[] rom, string entryFileName)
    {
        // THPS3's complete visible-art record is 0x70 bytes. Bind it against the
        // structurally located table so coincidental byte matches cannot route.
        if (record.Length == GbaThps3LevelArt.LevelRecordStride)
        {
            foreach (var level in GbaThps3LevelArt.FindLevels(rom))
            {
                var offset = level.LevelRecordOffset;
                if (offset < 0 || offset + record.Length > rom.Length)
                {
                    continue;
                }

                if (!rom.AsSpan(offset, record.Length).SequenceEqual(record))
                {
                    continue;
                }

                return new GbaLevel2DSource(rom, offset, $"level{level.Index}", thps3: level);
            }

            return null;
        }

        // A later cartridge's art record is bound by identity rather than a byte
        // search: the ROM's own level list already states where each one lives.
        if (record.Length == GbaLaterLevelArt.ArtRecordStride)
        {
            foreach (var level in GbaLaterLevelArt.FindLevels(rom))
            {
                var offset = level.ArtRecordOffset;
                if (offset < 0 || offset + record.Length > rom.Length)
                {
                    continue;
                }

                if (!rom.AsSpan(offset, record.Length).SequenceEqual(record))
                {
                    continue;
                }

                return new GbaLevel2DSource(
                    rom, level.LevelRecordOffset, $"level{level.Index}", level);
            }

            return null;
        }

        var trueRecord = GbaLevelCarver.FindRecordOffset(rom, record);
        if (trueRecord < 0)
        {
            return null;
        }

        // The ROM names its own levels; the carved entry name is the join key,
        // exactly as MeshModelParser.ParseGbaLevel resolves it.
        var name = entryFileName;
        foreach (var carved in GbaLevelCarver.ListLevels(rom))
        {
            if (!carved.EntryName.EndsWith(entryFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            name = carved.Name;
            break;
        }

        return new GbaLevel2DSource(rom, trueRecord, name);
    }

    /// <summary>
    ///     The scan-relative <see cref="GbaLevelImages.GbaLevel" /> the art renderer
    ///     needs. Only <c>RecordAddress</c> is read for a colour render, and it sits
    ///     0x144 past the true record — the same reconstruction
    ///     <c>GbaLevelGeometryWriter</c> performs to texture its surface.
    /// </summary>
    private GbaLevelImages.GbaLevel ScanLevel()
    {
        return new GbaLevelImages.GbaLevel((uint)(0x08000000 + _trueRecordOffset + 0x144), 0, 0, 0);
    }

    private Level2DRender? RenderArt()
    {
        if (_thps3 is { } thps3)
        {
            var thps3Art = GbaThps3LevelArt.RenderColourSurface(_rom, thps3);
            return thps3Art == null
                ? null
                : new Level2DRender(thps3Art.Value.Width, thps3Art.Value.Height, thps3Art.Value.Rgba);
        }

        if (_later is { } later)
        {
            var laterArt = GbaLaterLevelArt.RenderColourSurface(_rom, later);
            return laterArt == null
                ? null
                : new Level2DRender(laterArt.Value.Width, laterArt.Value.Height, laterArt.Value.Rgba);
        }

        var art = GbaLevelImages.RenderColourSurface(_rom, ScanLevel());
        return art == null ? null : new Level2DRender(art.Value.Width, art.Value.Height, art.Value.Rgba);
    }

    private Level2DRender? RenderOverlay()
    {
        // THPS3 and the later games have no decoded stored art origin yet. Their
        // collision layer remains independently useful (with THPS3's documented
        // empty-scene state), but an overlay would imply a registration we cannot
        // substantiate.
        if (_thps3 != null || _later != null)
        {
            return null;
        }

        var art = GbaLevelImages.RenderColourSurface(_rom, ScanLevel());
        if (art == null)
        {
            return null;
        }

        return Wrap(GbaCollisionRenderer.RenderArtOverlay(
            _rom, _trueRecordOffset, art.Value.Width, art.Value.Height, art.Value.Rgba));
    }

    private Level2DRender? RenderCollision()
    {
        if (_thps3 is { } thps3)
        {
            return Wrap(GbaCollisionRenderer.Render(_rom, thps3));
        }

        return Wrap(_later is { } later
            ? GbaCollisionRenderer.Render(_rom, later)
            : GbaCollisionRenderer.Render(_rom, _trueRecordOffset));
    }

    private static Level2DRender? Wrap(GbaCollisionRenderer.GbaCollisionRender? render)
    {
        return render == null
            ? null
            : new Level2DRender(render.Value.Width, render.Value.Height, render.Value.Rgba);
    }
}
