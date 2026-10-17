using System.Buffers.Binary;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>
///     CGB two-plane tiles, tilemap attributes and hardware sprite cells.
///     Layout follows Pan Docs Tile_Data, Tile_Maps, OAM and Palettes.
///     Colors use uncorrected RGB555 scaled to 8 bits (BizHawk's vivid policy).
/// </summary>
public static class GbcGraphics
{
    public static Rgba32 DecodeColor(ushort value)
    {
        return new Rgba32(
            Expand(value & 31), Expand((value >> 5) & 31), Expand((value >> 10) & 31), 255);
    }

    private static byte Expand(int value)
    {
        return (byte)((value * 255 + 15) / 31);
    }

    public static void DecodeTile(ReadOnlySpan<byte> source, Span<byte> indices)
    {
        if (source.Length != 16 || indices.Length != 64)
        {
            throw new ArgumentException("A GBC tile requires 16 source bytes and 64 destination pixels");
        }

        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                indices[y * 8 + x] = (byte)(((source[y * 2] >> (7 - x)) & 1)
                                        | (((source[y * 2 + 1] >> (7 - x)) & 1) << 1));
            }
        }
    }

    /// <summary>Renders a packed logical map using both 8 KiB VRAM banks and eight palettes.</summary>
    public static Image<Rgba32> RenderTilemap(ReadOnlySpan<byte> vram, ReadOnlySpan<byte> map,
        ReadOnlySpan<byte> attributes, ReadOnlySpan<byte> palettes, int widthTiles, int heightTiles,
        bool unsignedTileAddressing = true)
    {
        ValidateMemory(vram, palettes);
        // THPS1's fifth scrolling level is 64 by 1280 cells. Keep the total
        // pixel bound while allowing that source-authored vertical extent.
        if (widthTiles is < 1 or > 1024 || heightTiles is < 1 or > 2048
                                        || (long)widthTiles * heightTiles > 262144)
        {
            throw new ArgumentOutOfRangeException(nameof(widthTiles), "GBC map exceeds 16 million pixels");
        }

        var cells = widthTiles * heightTiles;
        if (map.Length != cells || attributes.Length != cells)
        {
            throw new InvalidDataException("GBC tile and attribute map extents must match their dimensions");
        }

        var result = new Image<Rgba32>(widthTiles * 8, heightTiles * 8);
        for (var cell = 0; cell < cells; cell++)
        {
            var flags = attributes[cell];
            var offset = ((flags & 8) != 0 ? 8192 : 0)
                         + (unsignedTileAddressing ? map[cell] * 16 : 4096 + unchecked((sbyte)map[cell]) * 16);
            DrawCell(result, vram.Slice(offset, 16), palettes.Slice((flags & 7) * 8, 8),
                cell % widthTiles * 8, cell / widthTiles * 8, (flags & 32) != 0, (flags & 64) != 0, false);
        }

        return result;
    }

    /// <summary>
    ///     Renders one CGB OAM cell at its local origin. Position/priority belong to its
    ///     owner; color zero is transparent. Tall cells ignore the tile index's low bit.
    /// </summary>
    public static Image<Rgba32> RenderSprite(ReadOnlySpan<byte> vram, ReadOnlySpan<byte> palettes,
        byte tile, byte attributes, bool tall)
    {
        ValidateMemory(vram, palettes);
        var result = new Image<Rgba32>(8, tall ? 16 : 8);
        var bank = (attributes & 8) != 0 ? 8192 : 0;
        var palette = palettes.Slice((attributes & 7) * 8, 8);
        var firstTile = tall ? tile & 254 : tile;
        var flipY = (attributes & 64) != 0;
        for (var part = 0; part < (tall ? 2 : 1); part++)
        {
            var sourceTile = firstTile + (tall && flipY ? 1 - part : part);
            DrawCell(result, vram.Slice(bank + sourceTile * 16, 16), palette, 0, part * 8,
                (attributes & 32) != 0, flipY, true);
        }

        return result;
    }

    private static void ValidateMemory(ReadOnlySpan<byte> vram, ReadOnlySpan<byte> palettes)
    {
        if (vram.Length != 16384 || palettes.Length != 64)
        {
            throw new InvalidDataException("CGB graphics require two 8 KiB VRAM banks and 64 palette bytes");
        }
    }

    /// <summary>Decodes one complete hardware cell into borrowed row-major pixels without allocating an image.</summary>
    /// <param name="tile">Exactly sixteen bytes containing the two bitplanes for one eight-by-eight cell.</param>
    /// <param name="palette">Exactly eight little-endian RGB555 bytes for this cell's four colors.</param>
    /// <param name="pixels">Exactly sixty-four caller-owned destination pixels, written in row-major order.</param>
    /// <param name="flipX">Reverses the source columns before writing the destination.</param>
    /// <param name="flipY">Reverses the source rows before writing the destination.</param>
    /// <param name="transparentZero">Writes transparent black for index zero, as the existing sprite policy requires.</param>
    /// <param name="cancellationToken">Cancels before decoding, between rows and before successful return.</param>
    /// <exception cref="ArgumentException">A source or destination has an incomplete or oversized cell extent.</exception>
    /// <exception cref="OperationCanceledException">Decoding is canceled; the caller must discard partial destination pixels.</exception>
    /// <remarks>Bank selection and signed tile addressing remain the caller's responsibility. Inputs stay borrowed
    /// and unchanged. Only fixed-size stack buffers are used; no destination or image ownership is acquired.</remarks>
    public static void DecodeCell(ReadOnlySpan<byte> tile, ReadOnlySpan<byte> palette, Span<Rgba32> pixels,
        bool flipX, bool flipY, bool transparentZero = false, CancellationToken cancellationToken = default)
    {
        if (tile.Length != 16)
        {
            throw new ArgumentException("A GBC cell requires exactly 16 tile bytes", nameof(tile));
        }
        if (palette.Length != 8)
        {
            throw new ArgumentException("A GBC cell requires exactly 8 palette bytes", nameof(palette));
        }
        if (pixels.Length != 64)
        {
            throw new ArgumentException("A GBC cell requires exactly 64 destination pixels", nameof(pixels));
        }
        cancellationToken.ThrowIfCancellationRequested();

        Span<byte> indices = stackalloc byte[64];
        DecodeTile(tile, indices);
        Span<Rgba32> colors = stackalloc Rgba32[4];
        for (var index = 0; index < 4; index++)
        {
            colors[index] = DecodeColor(BinaryPrimitives.ReadUInt16LittleEndian(palette.Slice(index * 2, 2)));
        }

        if (transparentZero)
        {
            colors[0] = default;
        }

        for (var y = 0; y < 8; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var x = 0; x < 8; x++)
            {
                pixels[y * 8 + x] = colors[indices[(flipY ? 7 - y : y) * 8 + (flipX ? 7 - x : x)]];
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Copies one decoded cell into the existing whole-map or sprite image without changing its placement.</summary>
    /// <param name="output">The existing caller-owned complete image.</param>
    /// <param name="tile">The already selected sixteen-byte tile from the caller's VRAM bank.</param>
    /// <param name="palette">The caller's selected eight-byte palette.</param>
    /// <param name="left">The unchanged image-space left edge.</param>
    /// <param name="top">The unchanged image-space top edge.</param>
    /// <param name="flipX">The original cell's horizontal flip.</param>
    /// <param name="flipY">The original cell's vertical flip.</param>
    /// <param name="transparentZero">The existing map or sprite index-zero policy.</param>
    private static void DrawCell(Image<Rgba32> output, ReadOnlySpan<byte> tile, ReadOnlySpan<byte> palette,
        int left, int top, bool flipX, bool flipY, bool transparentZero)
    {
        Span<Rgba32> pixels = stackalloc Rgba32[64];
        DecodeCell(tile, palette, pixels, flipX, flipY, transparentZero, CancellationToken.None);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                output[left + x, top + y] = pixels[y * 8 + x];
            }
        }
    }
}
