using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
///     Zodiac's baked two-dimensional scene art: mixed-depth tiles, 32-bit
///     metatile references, row-RLE planes and a BGR555 palette. Scene placement,
///     collision and runtime object/sky bindings are not described by this bank.
/// </summary>
public static class ZodiacScene
{
    public const int HeaderSize = 44;
    private const int MaxDimension = 8192;
    private const int MaxPixels = 32 * 1024 * 1024;

    /// <summary>
    ///     Validates all sections and selects the unique 8x8 or 16x16 tile layout
    ///     whose pixel pool, palette-id array and referenced remap tables close exactly.
    /// </summary>
    public static Scene Parse(ReadOnlySpan<byte> source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (source.Length < HeaderSize + 512)
        {
            throw new InvalidDataException("Truncated Zodiac scene header or palette");
        }

        var offsets = new int[7];
        var previous = 0;
        for (var i = 0; i < offsets.Length; i++)
        {
            var value = U32(source, i * 4);
            if (value > source.Length || value % 4 != 0 || (value != 0 && value <= previous))
            {
                throw new InvalidDataException("Invalid Zodiac scene section order or alignment");
            }

            offsets[i] = (int)value;
            if (value != 0)
            {
                previous = (int)value;
            }
        }

        if (offsets[0] != HeaderSize || offsets[1] <= HeaderSize || offsets[2] <= offsets[1]
            || offsets[6] != source.Length - 512)
        {
            throw new InvalidDataException("Zodiac scene sections do not close at the palette");
        }

        var tilesWide = U32(source, 28);
        var tilesHigh = U32(source, 32);
        var fourBpp = U32(source, 36);
        var total = U32(source, 40);
        if (tilesWide is 0 or > 1024 || tilesHigh is 0 or > 1024
                                     || total is 0 or > 131072 || fourBpp == 0 || fourBpp > total)
        {
            throw new InvalidDataException("Invalid Zodiac scene dimensions or tile counts");
        }

        var tileSize = 0;
        var paletteIds = 0;
        var remaps = 0;
        foreach (var candidate in (ReadOnlySpan<int>)[8, 16])
        {
            var pixelBytes = fourBpp * candidate * candidate / 2
                             + (total - fourBpp) * candidate * candidate;
            var ids = HeaderSize + pixelBytes;
            var palettes = (ids + fourBpp * 2L + 3) & ~3L;
            if (palettes >= offsets[1])
            {
                continue;
            }

            var max = 0;
            for (var i = 0; i < fourBpp; i++)
            {
                max = Math.Max(max, U16(source, (int)ids + i * 2));
            }

            if (palettes + (max + 1L) * 16 != offsets[1])
            {
                continue;
            }

            if (tileSize != 0)
            {
                throw new InvalidDataException("Ambiguous Zodiac scene tile dimensions");
            }

            tileSize = candidate;
            paletteIds = (int)ids;
            remaps = (int)palettes;
        }

        if (tileSize == 0 || tilesWide * tileSize > MaxDimension || tilesHigh * tileSize > MaxDimension
            || (long)tilesWide * tilesHigh * tileSize * tileSize > MaxPixels)
        {
            throw new InvalidDataException("Zodiac tile pool does not close or canvas exceeds limits");
        }

        var metaBytes = offsets[2] - offsets[1];
        if (metaBytes % 16 != 0 || metaBytes / 16 is 0 or > 32768)
        {
            throw new InvalidDataException("Invalid Zodiac metatile table size");
        }

        var refs = new uint[metaBytes / 4];
        for (var i = 0; i < refs.Length; i++)
        {
            refs[i] = U32(source, offsets[1] + i * 4);
            if ((refs[i] & 0x3FFFFFFF) >= total)
            {
                throw new InvalidDataException("Zodiac metatile references an absent tile");
            }
        }

        var planes = new List<Plane>();
        for (var i = 2; i <= 5; i++)
        {
            token.ThrowIfCancellationRequested();
            if (offsets[i] == 0)
            {
                continue;
            }

            var end = offsets.Skip(i + 1).First(value => value != 0);
            planes.Add(ReadPlane(source.Slice(offsets[i], end - offsets[i]), i - 2, offsets[i],
                ((int)tilesWide + 1) / 2, ((int)tilesHigh + 1) / 2, refs.Length / 4, token));
        }

        return new Scene(source.ToArray(), tileSize, (int)tilesWide, (int)tilesHigh,
            (int)fourBpp, (int)total, paletteIds, remaps, offsets[6], offsets[1], refs, planes);
    }

    /// <summary>Composites all planes in stored order, or renders one explicitly selected plane.</summary>
    public static RenderedImage Render(Scene scene, int? planeIndex = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var planes = planeIndex.HasValue
            ? scene.Planes.Where(plane => plane.Index == planeIndex.Value).ToArray()
            : scene.Planes.ToArray();
        if (planes.Length == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(planeIndex), "The selected plane does not exist");
        }

        var tilePixels = DecodeTiles(scene, token);
        var indices = new byte[scene.Width * scene.Height];
        var size = scene.TileSize;
        foreach (var plane in planes)
        {
            for (var y = 0; y < plane.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < plane.Width; x++)
                {
                    var meta = plane.Metatiles[y * plane.Width + x];
                    if (meta == 0)
                    {
                        continue;
                    }

                    for (var quad = 0; quad < 4; quad++)
                    {
                        var reference = scene.TileReferences[meta * 4 + quad];
                        var tile = (int)(reference & 0x3FFFFFFF);
                        if (tile == 0)
                        {
                            continue;
                        }

                        var left = (x * 2 + quad % 2) * size;
                        var top = (y * 2 + quad / 2) * size;
                        for (var py = 0; py < size && top + py < scene.Height; py++)
                        {
                            var sourceY = (reference & 0x80000000) == 0 ? py : size - 1 - py;
                            for (var px = 0; px < size && left + px < scene.Width; px++)
                            {
                                var sourceX = (reference & 0x40000000) == 0 ? px : size - 1 - px;
                                var index = tilePixels[tile * size * size + sourceY * size + sourceX];
                                if (index != 0)
                                {
                                    indices[(top + py) * scene.Width + left + px] = index;
                                }
                            }
                        }
                    }
                }
            }
        }

        var rgba = new byte[indices.Length * 4];
        for (var i = 0; i < indices.Length; i++)
        {
            var index = indices[i];
            if (index == 0)
            {
                continue;
            }

            var colour = U16(scene.Data, scene.PaletteOffset + index * 2);
            for (var channel = 0; channel < 3; channel++)
            {
                var value = (colour >> (channel * 5)) & 31;
                rgba[i * 4 + channel] = (byte)((value << 3) | (value >> 2));
            }

            rgba[i * 4 + 3] = 255;
        }

        return new RenderedImage(scene.Width, scene.Height, rgba);
    }

    private static byte[] DecodeTiles(Scene scene, CancellationToken token)
    {
        var size = scene.TileSize;
        var pixels = new byte[scene.TileCount * size * size];
        for (var tile = 0; tile < scene.TileCount; tile++)
        {
            if ((tile & 255) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var fourBpp = tile < scene.FourBppTileCount;
            var source = HeaderSize + (fourBpp
                ? tile * size * size / 2
                : scene.FourBppTileCount * size * size / 2 + (tile - scene.FourBppTileCount) * size * size);
            if (!fourBpp)
            {
                scene.Data.AsSpan(source, size * size).CopyTo(pixels.AsSpan(tile * size * size));
                continue;
            }

            var remap = scene.PaletteRemapsOffset + U16(scene.Data, scene.PaletteIdsOffset + tile * 2) * 16;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    // Each little-endian 32-bit word contributes eight pixels,
                    // most significant nibble first, including 16-wide menu tiles.
                    pixels[tile * size * size + y * size + x] = ReadFourBitPixel(scene, source, remap, x, y);
                }
            }
        }

        return pixels;
    }

    /// <summary>Samples one original tile without expanding the cartridge's complete tile pool.</summary>
    internal static byte ReadTilePixel(Scene scene, int tile, int x, int y)
    {
        var area = scene.TileSize * scene.TileSize;
        if (tile >= scene.FourBppTileCount)
            return scene.Data[HeaderSize + scene.FourBppTileCount * area / 2 +
                (tile - scene.FourBppTileCount) * area + y * scene.TileSize + x];
        var remap = scene.PaletteRemapsOffset + U16(scene.Data, scene.PaletteIdsOffset + tile * 2) * 16;
        return ReadFourBitPixel(scene, HeaderSize + tile * area / 2, remap, x, y);
    }

    private static byte ReadFourBitPixel(Scene scene, int source, int remap, int x, int y)
    {
        var packed = scene.Data[source + y * scene.TileSize / 2 + x / 8 * 4 + 3 - x % 8 / 2];
        return scene.Data[remap + (x % 2 == 0 ? packed >> 4 : packed & 15)];
    }

    private static Plane ReadPlane(ReadOnlySpan<byte> data, int index, int offset,
        int expectedWidth, int expectedHeight, int metaCount, CancellationToken token)
    {
        if (data.Length < 4)
        {
            throw new InvalidDataException("Truncated Zodiac plane header");
        }

        var width = U16(data, 0);
        var height = U16(data, 2);
        var streamBase = 4 + height * 4;
        if (width != expectedWidth || height != expectedHeight || streamBase > data.Length)
        {
            throw new InvalidDataException("Zodiac plane dimensions do not match the scene");
        }

        var cells = new ushort[width * height];
        var furthest = streamBase;
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var cursorLong = streamBase + U32(data, 4 + y * 4) * 2L;
            if (cursorLong > data.Length - 2)
            {
                throw new InvalidDataException("Zodiac plane row points beyond its section");
            }

            var cursor = (int)cursorLong;
            var x = 0;
            while (x < width)
            {
                if (cursor > data.Length - 2)
                {
                    throw new InvalidDataException("Truncated Zodiac plane opcode");
                }

                var op = U16(data, cursor);
                cursor += 2;
                var kind = op >> 14;
                var count = kind < 2 ? 1 : op & 0x3FFF;
                if (count == 0 || count > width - x)
                {
                    throw new InvalidDataException("Zodiac plane run exceeds row width");
                }

                var needed = kind switch { < 2 => 0, 2 => 2, _ => count * 2 };
                if (needed > data.Length - cursor)
                {
                    throw new InvalidDataException("Truncated Zodiac plane values");
                }

                for (var i = 0; i < count; i++)
                {
                    var value = kind switch
                    {
                        < 2 => op,
                        2 => U16(data, cursor),
                        _ => U16(data, cursor + i * 2)
                    };
                    if (value >= metaCount)
                    {
                        throw new InvalidDataException("Zodiac plane references an absent metatile");
                    }

                    cells[y * width + x++] = value;
                }

                cursor += needed;
            }

            furthest = Math.Max(furthest, cursor);
        }

        if (((furthest + 3) & ~3) != data.Length)
        {
            throw new InvalidDataException("Zodiac plane has unclaimed trailing data");
        }

        return new Plane(index, offset, data.Length, width, height, cells);
    }

    private static uint U32(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(offset, 2));
    }

    public sealed record Plane(int Index, int Offset, int StoredSize, int Width, int Height, ushort[] Metatiles);

    public sealed record Scene(
        byte[] Data,
        int TileSize,
        int TilesWide,
        int TilesHigh,
        int FourBppTileCount,
        int TileCount,
        int PaletteIdsOffset,
        int PaletteRemapsOffset,
        int PaletteOffset,
        int MetatileOffset,
        uint[] TileReferences,
        IReadOnlyList<Plane> Planes)
    {
        public int Width => TilesWide * TileSize;
        public int Height => TilesHigh * TileSize;
        public int MetatileCount => TileReferences.Length / 4;
        public int PaletteRemapCount => (MetatileOffset - PaletteRemapsOffset) / 16;
    }

    public sealed record RenderedImage(int Width, int Height, byte[] Rgba);
}
