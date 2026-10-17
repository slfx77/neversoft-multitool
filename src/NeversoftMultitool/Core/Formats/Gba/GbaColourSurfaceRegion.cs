using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>Composites THPS2 art regions from original ROM tiles and immutable decoded palette/metatile metadata.</summary>
/// <remarks>The containing source retains the unmodified borrowed ROM. This object stores no full RGBA surface,
/// owns no output, and permits concurrent regional renders into separate caller-owned destinations.</remarks>
internal sealed class GbaColourSurfaceRegion
{
    private readonly byte[] _rom;
    private readonly byte[] _palette;
    private readonly byte[] _metatiles;
    private readonly byte[][] _planes;
    private readonly int _poolOffset;
    private readonly int _tileCount;
    private readonly int _metatileCount;

    /// <summary>Captures only metadata already validated by the original THPS2 art reader.</summary>
    /// <param name="rom">The borrowed immutable original ROM, including the original tile pool.</param>
    /// <param name="palette">The owned decoded 256-entry RGBA palette.</param>
    /// <param name="metatiles">The owned decoded row-major four-tile metatile table.</param>
    /// <param name="planes">The owned original painter-ordered metatile maps.</param>
    /// <param name="size">Original positive bounded pixel dimensions.</param>
    /// <param name="tables">Original tile-pool offset and exact tile/metatile counts.</param>
    internal GbaColourSurfaceRegion(byte[] rom, byte[] palette, byte[] metatiles, byte[][] planes,
        (int Width, int Height) size, (int PoolOffset, int TileCount, int MetatileCount) tables)
    {
        _rom = rom;
        _palette = palette;
        _metatiles = metatiles;
        _planes = planes;
        Width = size.Width;
        Height = size.Height;
        _poolOffset = tables.PoolOffset;
        _tileCount = tables.TileCount;
        _metatileCount = tables.MetatileCount;
    }

    /// <summary>Gets the original pixel width, excluding requested tile padding.</summary>
    internal int Width { get; }

    /// <summary>Gets the original pixel height, excluding requested tile padding.</summary>
    internal int Height { get; }

    /// <summary>Renders intersecting metatiles directly into the caller's exact packed rectangle.</summary>
    /// <param name="left">Nonnegative original pixel X.</param>
    /// <param name="top">Nonnegative original pixel Y.</param>
    /// <param name="width">Positive requested pixel width and output row stride.</param>
    /// <param name="height">Positive requested pixel height.</param>
    /// <param name="destination">Borrowed packed RGBA output, never retained.</param>
    /// <param name="token">Cancels clearing, background initialization and metatile composition.</param>
    /// <exception cref="ArgumentException">The packed byte extent is invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A requested coordinate or extent is invalid.</exception>
    /// <exception cref="OperationCanceledException">Rendering is canceled; partial pixels must not be published.</exception>
    internal void RenderRegion(int left, int top, int width, int height, Memory<byte> destination,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ValidateRegion(left, top, width, height, destination);
        InitializeBackground(left, top, width, height, destination, token);
        var right = Math.Min(Width, left + width);
        var bottom = Math.Min(Height, top + height);
        if (left >= right || top >= bottom)
        {
            return;
        }
        var region = (Left: left, Top: top, Width: width, Height: height);
        var mapWidth = Width / 16;
        foreach (var plane in _planes)
        {
            for (var y = top / 16; y < (bottom + 15) / 16; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = left / 16; x < (right + 15) / 16; x++)
                {
                    PaintMetatile(plane, (y * mapWidth + x) * 2, (x * 16, y * 16), region, destination, token);
                }
            }
        }
    }

    /// <summary>Rejects invalid packed requests before reading metadata or touching destination bytes.</summary>
    /// <param name="left">Requested original pixel X.</param>
    /// <param name="top">Requested original pixel Y.</param>
    /// <param name="width">Requested output stride in pixels.</param>
    /// <param name="height">Requested output height.</param>
    /// <param name="destination">The exact caller-owned packed extent.</param>
    /// <exception cref="ArgumentOutOfRangeException">Coordinates, positive extents or far edges are invalid.</exception>
    /// <exception cref="ArgumentException">The representable packed byte extent does not exactly match.</exception>
    internal static void ValidateRegion(int left, int top, int width, int height, Memory<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(left);
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, int.MaxValue - left);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, int.MaxValue - top);
        var pixels = (long)width * height;
        if (pixels > int.MaxValue / 4 || destination.Length != pixels * 4)
        {
            throw new ArgumentException("The destination must match the exact packed RGBA region.", nameof(destination));
        }
    }

    /// <summary>Clears one validated packed region in bounded chunks without preparing any source metadata.</summary>
    /// <param name="destination">The exact borrowed output extent to clear.</param>
    /// <param name="token">Cancels between bounded chunks and before successful return.</param>
    /// <exception cref="OperationCanceledException">The request is canceled; partial pixels must not be published.</exception>
    internal static void ClearDestination(Memory<byte> destination, CancellationToken token)
    {
        var pixels = destination.Span;
        var clearOffset = 0;
        while (clearOffset < pixels.Length)
        {
            token.ThrowIfCancellationRequested();
            var length = Math.Min(65536, pixels.Length - clearOffset);
            pixels.Slice(clearOffset, length).Clear();
            clearOffset += length;
        }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Clears padding in bounded chunks and fills only original image pixels with the existing opaque backdrop.</summary>
    /// <param name="left">Requested original pixel X.</param>
    /// <param name="top">Requested original pixel Y.</param>
    /// <param name="width">Full packed output row stride.</param>
    /// <param name="height">Full packed output height.</param>
    /// <param name="destination">The validated final borrowed buffer.</param>
    /// <param name="token">Cancels between clearing chunks and background rows.</param>
    private void InitializeBackground(int left, int top, int width, int height, Memory<byte> destination,
        CancellationToken token)
    {
        ClearDestination(destination, token);
        var pixels = destination.Span;
        var right = Math.Min(Width, left + width);
        var bottom = Math.Min(Height, top + height);
        for (var y = top; y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = left; x < right; x++)
            {
                var offset = ((y - top) * width + x - left) * 4;
                pixels[offset] = 0x12;
                pixels[offset + 1] = 0x12;
                pixels[offset + 2] = 0x16;
                pixels[offset + 3] = 0xFF;
            }
        }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Resolves one original metatile and applies its four tiles in the existing row-major order.</summary>
    /// <param name="plane">The original painter plane's immutable decoded map.</param>
    /// <param name="cellOffset">The exact two-byte map entry offset.</param>
    /// <param name="position">Original pixel position of this metatile.</param>
    /// <param name="region">The requested final packed rectangle.</param>
    /// <param name="destination">Borrowed output including previously painted planes.</param>
    /// <param name="token">Cancels each intersecting tile through the existing regional painter.</param>
    private void PaintMetatile(byte[] plane, int cellOffset, (int X, int Y) position,
        (int Left, int Top, int Width, int Height) region, Memory<byte> destination, CancellationToken token)
    {
        int metatile = BinaryPrimitives.ReadUInt16LittleEndian(plane.AsSpan(cellOffset, 2));
        if (metatile >= _metatileCount)
        {
            return;
        }
        for (var quad = 0; quad < 4; quad++)
        {
            int tile = BinaryPrimitives.ReadUInt16LittleEndian(_metatiles.AsSpan(metatile * 8 + quad * 2, 2));
            if (tile == 0 || tile >= _tileCount)
            {
                continue;
            }
            PaintTile(tile, position.X + quad % 2 * 8, position.Y + quad / 2 * 8, region, destination, token);
        }
    }

    /// <summary>Applies the existing 8bpp palette-key rule while clipping a single original tile to the requested rectangle.</summary>
    /// <param name="tile">The validated nonblank original tile index.</param>
    /// <param name="left">The tile's original pixel X.</param>
    /// <param name="top">The tile's original pixel Y.</param>
    /// <param name="region">The complete requested packed rectangle.</param>
    /// <param name="destination">The borrowed final pixels, including earlier painter planes.</param>
    /// <param name="token">Cancels before each intersecting tile row.</param>
    private void PaintTile(int tile, int left, int top, (int Left, int Top, int Width, int Height) region,
        Memory<byte> destination, CancellationToken token)
    {
        var pixels = destination.Span;
        var right = Math.Min(left + 8, region.Left + region.Width);
        var bottom = Math.Min(top + 8, region.Top + region.Height);
        for (var y = Math.Max(top, region.Top); y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = Math.Max(left, region.Left); x < right; x++)
            {
                var index = _rom[_poolOffset + tile * 64 + (y - top) * 8 + x - left];
                if (index == 0)
                {
                    continue;
                }
                var offset = ((y - region.Top) * region.Width + x - region.Left) * 4;
                pixels[offset] = _palette[index * 4];
                pixels[offset + 1] = _palette[index * 4 + 1];
                pixels[offset + 2] = _palette[index * 4 + 2];
                pixels[offset + 3] = 0xFF;
            }
        }
    }
}
