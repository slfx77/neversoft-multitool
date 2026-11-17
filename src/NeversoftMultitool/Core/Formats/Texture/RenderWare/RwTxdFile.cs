using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Texture.RenderWare;

using static RwChunkReader;

/// <summary>
///     Parses RenderWare 3.x Texture Dictionary (TXD) files to extract textures as RGBA pixel data.
///     Used for THPS3 PS2 .tex files which use RenderWare format instead of Neversoft's custom binary.
///     RW version 3.1.0 (stamp 0x0310). Chunk-based container with PS2-native rasters.
///     Format reference: librw (aap/librw), GTAModding wiki, hex analysis of THPS3 files.
/// </summary>
public static class RwTxdFile
{
    /// <summary>Prepares complete level-zero PS2 source components and registers without export alpha repair.</summary>
    /// <param name="data">Borrowed complete TXD bytes; decoded component storage is independently owned.</param>
    /// <param name="cancellationToken">Cancels every texture and decoded row before publication.</param>
    /// <returns>Exact named source rasters; sampler/TEXA and pipeline admission remain explicit caller obligations.</returns>
    /// <exception cref="ArgumentNullException">The borrowed dictionary bytes are null.</exception>
    /// <exception cref="OperationCanceledException">Cancellation occurs before complete dictionary publication.</exception>
    /// <exception cref="InvalidDataException">A declared layout, level or extent is unsupported or incomplete.</exception>
    internal static IReadOnlyList<RwPs2NativeTexture> ParseNative(byte[] data, CancellationToken cancellationToken = default)
        => RwTxdNativeReader.Read(data, cancellationToken);

    // RW rasterFormat flags
    private const int FmtPal4 = 0x4000;
    private const int FmtPal8 = 0x2000;
    private const int FmtMask = 0x0F00;
    private const int FmtC1555 = 0x0100; // ABGR1555 palette entries (16-bit)

    /// <summary>
    ///     Parses an RW TXD file and returns all extracted textures.
    /// </summary>
    public static Ps2TexResult Parse(string filePath)
    {
        try
        {
            return Parse(File.ReadAllBytes(filePath));
        }
        catch (Exception ex)
        {
            return Ps2TexResult.Fail(ex.Message);
        }
    }

    /// <summary>
    ///     Parses an RW TXD from a byte array.
    /// </summary>
    public static Ps2TexResult Parse(byte[] data)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(data);
            if (data.Length < 12)
            {
                return Ps2TexResult.Fail("File too small");
            }

            var offset = 0;
            var (type, size, _) = ReadChunkHeader(data, ref offset);
            if (type != RW_TEX_DICT)
            {
                return Ps2TexResult.Fail($"Not an RW TexDict (got 0x{type:X4})");
            }

            var dictEndLong = offset + size;
            if (dictEndLong > data.Length)
            {
                return Ps2TexResult.Fail("RW TexDict chunk exceeds file bounds.");
            }

            var dictEnd = (int)dictEndLong;

            // First child: Struct with textureCount(u16) + deviceId(u16)
            if (!TryReadStruct(data, ref offset, dictEnd, out _, out var sSize))
            {
                return Ps2TexResult.Fail("Expected Struct chunk in TexDict");
            }

            if (sSize < 4 || sSize > (uint)(dictEnd - offset))
            {
                return Ps2TexResult.Fail("RW TexDict Struct chunk is truncated.");
            }

            var textureCount = BitConverter.ToUInt16(data, offset);
            offset += (int)sSize;

            var textures = new List<Ps2Texture>();

            for (var i = 0; i < textureCount; i++)
            {
                if (offset < 0 ||
                    (long)offset + 12 > dictEnd ||
                    (long)offset + 12 > data.Length)
                {
                    return Ps2TexResult.Fail(
                        $"RW TexDict is truncated before declared texture {i + 1} of {textureCount}.");
                }

                var (tType, tSize, _) = ReadChunkHeader(data, ref offset);
                var texEnd = offset + (int)tSize;

                if (tType == RW_TEX_NATIVE)
                {
                    var tex = ParseTextureNative(data, ref offset, texEnd);
                    if (tex != null)
                    {
                        textures.Add(tex);
                    }
                }

                offset = texEnd; // ensure we advance past the entire chunk
            }

            return new Ps2TexResult(textures);
        }
        catch (Exception ex)
        {
            return Ps2TexResult.Fail(ex.Message);
        }
    }

    /// <summary>
    ///     Parses one TextureNative chunk: platform info, name, mask, raster data.
    /// </summary>
    private static Ps2Texture? ParseTextureNative(byte[] data, ref int offset, int endOffset)
    {
        // Child 1: Struct — platformId("PS2\0") + filterAddressing(u32)
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var s1Size))
        {
            return null;
        }

        offset += (int)s1Size;

        // Child 2: String — texture name
        if (!TryReadChunk(data, ref offset, endOffset, RW_STRING, out var nameSize))
        {
            return null;
        }

        var name = ReadNullTerminatedString(data, offset, (int)nameSize);
        offset += (int)nameSize;

        // Child 3: String — mask name (usually empty, skip)
        if (!TryReadChunk(data, ref offset, endOffset, RW_STRING, out var maskSize))
        {
            return null;
        }

        offset += (int)maskSize;

        // Child 4: Struct — raster container
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var rasterContainerSize))
        {
            return null;
        }

        var rasterEnd = offset + (int)rasterContainerSize;

        // Raster sub-child 1: Struct — StreamRasterExt header (64 bytes)
        if (!TryReadStruct(data, ref offset, endOffset, out _, out var headerSize))
        {
            return null;
        }

        if (headerSize < 64 || offset + 64 > data.Length)
        {
            return null;
        }

        var hdr = offset;
        var width = BitConverter.ToInt32(data, hdr);
        var height = BitConverter.ToInt32(data, hdr + 4);
        var depth = BitConverter.ToInt32(data, hdr + 8);
        var rasterFormat = BitConverter.ToUInt16(data, hdr + 12);
        // version=1 marks PSMT8 pixel data swizzled into PSMCT32 block layout
        // (THPS3 MODEL TXDs; level TXDs ship version=0 linear)
        var rasterVersion = BitConverter.ToUInt16(data, hdr + 14);
        // tex0 at hdr+16, paletteOffset at hdr+24, tex1low at hdr+28
        // miptbp1 at hdr+32, miptbp2 at hdr+40
        var pixelSize = BitConverter.ToInt32(data, hdr + 48);
        var paletteSize = BitConverter.ToInt32(data, hdr + 52);
        offset += (int)headerSize;

        if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
        {
            return null;
        }

        // Raster sub-child 2: Struct — pixel + palette data (combined in one chunk for version 0)
        if (!TryReadStruct(data, ref offset, rasterEnd, out _, out var dataChunkSize))
        {
            return null;
        }

        var pixelDataOffset = offset;
        var actualPixelSize = Math.Min(pixelSize, (int)dataChunkSize);

        // Palette follows pixel data within the same Struct chunk
        byte[]? paletteData = null;
        if (paletteSize > 0)
        {
            var paletteOffset = offset + pixelSize;
            if (paletteOffset + paletteSize <= offset + (int)dataChunkSize &&
                paletteOffset + paletteSize <= data.Length)
            {
                paletteData = new byte[paletteSize];
                Array.Copy(data, paletteOffset, paletteData, 0, paletteSize);
            }
        }

        offset += (int)dataChunkSize;

        // Decode to RGBA
        var pixelData = data.AsSpan(pixelDataOffset, actualPixelSize);
        var pixels = DecodeRaster(pixelData, width, height, depth, rasterFormat, paletteData, rasterVersion);
        if (pixels == null)
        {
            return null;
        }

        // Strip file extension from texture name for cleaner output filenames
        var displayName = name;
        var extIdx = name.LastIndexOf('.');
        if (extIdx > 0)
        {
            displayName = name[..extIdx];
        }

        // Use CRC-32 hash of the name for the Checksum field
        var checksum = QbKey.QbKey.Hash(name);

        // Determine PSM from depth/format for metadata
        var psm = DepthToPsm(depth, rasterFormat);

        return new Ps2Texture(checksum, width, height, psm, 0x00, pixels, displayName);
    }

    private static byte[]? DecodeRaster(ReadOnlySpan<byte> pixelData, int width, int height,
        int depth, int rasterFormat, byte[]? paletteData, ushort rasterVersion = 0)
    {
        var pixels = new byte[width * height * 4];
        var isPal4 = (rasterFormat & FmtPal4) != 0;
        var isPal8 = (rasterFormat & FmtPal8) != 0;

        // Expand 16-bit ABGR1555 palette to 32-bit RGBA if needed
        if (paletteData != null && (rasterFormat & FmtMask) == FmtC1555)
        {
            paletteData = ExpandClut16To32(paletteData);
        }

        if (isPal4 && depth == 4 && paletteData != null)
        {
            DecodePsmt4(pixelData, pixels, width, height, paletteData);
        }
        else if (isPal8 && depth == 8 && paletteData != null)
        {
            // PSMT8 256-entry CLUTs are stored in CSM1 order — un-swizzle after
            // any 16-bit→32-bit expansion so we always operate on 4-byte entries
            SwizzleCsm1(paletteData);

            // Raster version 1 (THPS3 model TXDs, 115 textures across ~93 files)
            // stores the 8-bit indices swizzled into PSMCT32 block layout —
            // reading them linear scrambles the atlas (e.g. ped_Bum_A).
            if (rasterVersion == 1)
            {
                var linear = Unswizzle8(pixelData, width, height);
                DecodePsmt8(linear, pixels, width, height, paletteData);
            }
            else
            {
                DecodePsmt8(pixelData, pixels, width, height, paletteData);
            }
        }
        else if (depth == 32)
        {
            DecodePsmct32(pixelData, pixels, width, height);
        }
        else if (depth == 16)
        {
            DecodePsmct16(pixelData, pixels, width, height);
        }
        else
        {
            return null;
        }

        FixAllZeroAlpha(pixels);
        return pixels;
    }

    // ── Pixel decode methods (self-contained, matching PS2 GS formats) ──

    /// <summary>
    ///     Standard PS2 GS un-swizzle for 8-bit indices stored in PSMCT32 block
    ///     layout (the classic block/column/byte formula used by every PS2
    ///     texture tool). Applies to RW raster version 1.
    /// </summary>
    private static byte[] Unswizzle8(ReadOnlySpan<byte> src, int width, int height)
    {
        var dst = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var block = (y & ~0xF) * width + (x & ~0xF) * 2;
                var swap = (((y + 2) >> 2) & 1) * 4;
                var ypos = (((y & ~3) >> 1) + (y & 1)) & 7;
                var column = ypos * width * 2 + ((x + swap) & 7) * 4;
                var byteNum = ((y >> 1) & 1) + ((x >> 2) & 2);
                var idx = block + column + byteNum;
                if (idx < src.Length)
                {
                    dst[y * width + x] = src[idx];
                }
            }
        }

        return dst;
    }

    private static void DecodePsmct32(ReadOnlySpan<byte> src, byte[] dst, int width, int height)
    {
        var count = Math.Min(width * height, src.Length / 4);
        for (var i = 0; i < count; i++)
        {
            var si = i * 4;
            var di = i * 4;
            dst[di] = src[si]; // R
            dst[di + 1] = src[si + 1]; // G
            dst[di + 2] = src[si + 2]; // B
            dst[di + 3] = ScaleAlpha(src[si + 3]);
        }
    }

    private static void DecodePsmct16(ReadOnlySpan<byte> src, byte[] dst, int width, int height)
    {
        var count = Math.Min(width * height, src.Length / 2);
        for (var i = 0; i < count; i++)
        {
            var si = i * 2;
            var pixel = (ushort)(src[si] | (src[si + 1] << 8));
            var di = i * 4;
            dst[di] = (byte)(((pixel & 0x1F) << 3) | ((pixel & 0x1F) >> 2));
            dst[di + 1] = (byte)((((pixel >> 5) & 0x1F) << 3) | (((pixel >> 5) & 0x1F) >> 2));
            dst[di + 2] = (byte)((((pixel >> 10) & 0x1F) << 3) | (((pixel >> 10) & 0x1F) >> 2));
            dst[di + 3] = 255;
        }
    }

    private static void DecodePsmt8(ReadOnlySpan<byte> src, byte[] dst, int width, int height,
        byte[] clut)
    {
        var count = Math.Min(width * height, src.Length);
        for (var i = 0; i < count; i++)
        {
            var ci = src[i] * 4;
            var di = i * 4;
            if (ci + 4 <= clut.Length)
            {
                dst[di] = clut[ci];
                dst[di + 1] = clut[ci + 1];
                dst[di + 2] = clut[ci + 2];
                dst[di + 3] = ScaleAlpha(clut[ci + 3]);
            }
        }
    }

    private static void DecodePsmt4(ReadOnlySpan<byte> src, byte[] dst, int width, int height,
        byte[] clut)
    {
        var totalPixels = width * height;
        for (var i = 0; i < totalPixels; i++)
        {
            var byteIndex = i >> 1;
            if (byteIndex >= src.Length)
            {
                break;
            }

            var colorIndex = (i & 1) == 0
                ? src[byteIndex] & 0x0F
                : (src[byteIndex] >> 4) & 0x0F;

            var ci = colorIndex * 4;
            var di = i * 4;
            if (ci + 4 <= clut.Length)
            {
                dst[di] = clut[ci];
                dst[di + 1] = clut[ci + 1];
                dst[di + 2] = clut[ci + 2];
                dst[di + 3] = ScaleAlpha(clut[ci + 3]);
            }
        }
    }

    /// <summary>
    ///     CSM1 CLUT swizzle for PSMT8: swap entries [j+8..j+15] with [j+16..j+23] in each group of 32.
    /// </summary>
    private static void SwizzleCsm1(byte[] clut)
    {
        const int entrySize = 4; // RGBA32
        for (var group = 0; group < 256; group += 32)
        {
            for (var i = 0; i < 8; i++)
            {
                var a = (group + 8 + i) * entrySize;
                var b = (group + 16 + i) * entrySize;
                if (a + entrySize > clut.Length || b + entrySize > clut.Length)
                {
                    break;
                }

                for (var c = 0; c < entrySize; c++)
                {
                    (clut[a + c], clut[b + c]) = (clut[b + c], clut[a + c]);
                }
            }
        }
    }

    /// <summary>
    ///     Expands a 16-bit ABGR1555 CLUT to 32-bit RGBA (4 bytes per entry).
    ///     PS2 GS PSMCT16 layout: bit 15 = A, bits 10-14 = B, bits 5-9 = G, bits 0-4 = R.
    /// </summary>
    private static byte[] ExpandClut16To32(byte[] clut16)
    {
        var entryCount = clut16.Length / 2;
        var clut32 = new byte[entryCount * 4];
        for (var i = 0; i < entryCount; i++)
        {
            var pixel = (ushort)(clut16[i * 2] | (clut16[i * 2 + 1] << 8));
            var r = pixel & 0x1F;
            var g = (pixel >> 5) & 0x1F;
            var b = (pixel >> 10) & 0x1F;
            var a = (pixel >> 15) & 1;
            clut32[i * 4] = (byte)((r << 3) | (r >> 2));
            clut32[i * 4 + 1] = (byte)((g << 3) | (g >> 2));
            clut32[i * 4 + 2] = (byte)((b << 3) | (b >> 2));
            clut32[i * 4 + 3] = (byte)(a * 255);
        }

        return clut32;
    }

    private static byte ScaleAlpha(byte gsAlpha)
    {
        return (byte)Math.Min(gsAlpha * 255 / 128, 255);
    }

    private static void FixAllZeroAlpha(byte[] pixels)
    {
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
            {
                return;
            }
        }

        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }
    }

    private static uint DepthToPsm(int depth, int rasterFormat)
    {
        return depth switch
        {
            4 when (rasterFormat & FmtPal4) != 0 => 0x14, // PSMT4
            8 when (rasterFormat & FmtPal8) != 0 => 0x13, // PSMT8
            32 => 0x00, // PSMCT32
            16 => 0x02, // PSMCT16
            _ => 0xFF
        };
    }

}
