using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2;

/// <summary>
///     Parses PS2 TEX and IMG texture files to extract textures as RGBA pixel data.
///     TEX files (versions 3-5): Multi-texture dictionary with groups (THPS4, THUG, THUG2).
///     IMG files (version 2): Single-texture loadscreen format (THPS4, THUG, THUG2).
///     IMG files (version 4): THAW single-texture format with embedded GIF transfer packets.
///     Format from THUG source: Gfx/NGPS/NX/texture.cpp, gs.h.
/// </summary>
public static class Ps2TexFile
{
    // MXL bit 30 signals GS-swizzled pixel data (THUG2+).
    // Pixel indices are stored in PS2 GS VRAM tiled layout rather than linear scan-line order.
    private const int MxlFlagGsSwizzled = 0x40000000;

    // Two levels of Disney's Extreme Skate Adventure have such groups, each with a single picture without a palette.
    private const uint GroupHasTail = 8;
    private const int GroupTailSize = 64;

    /// <summary>How many bytes follow the textures of a group.</summary>
    /// <param name="groupFlags">The flags of the group.</param>
    internal static int GetGroupTailSize(uint groupFlags) => (groupFlags & GroupHasTail) != 0 ? GroupTailSize : 0;

    /// <summary>
    ///     Parses a PS2 TEX or IMG file and returns all extracted textures.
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

    /// <summary>In-memory variant of <see cref="Parse(string)" />.</summary>
    public static Ps2TexResult Parse(byte[] data) => Parse(data, fixAllZeroAlpha: true);

    /// <summary>Controls whether a fully transparent native TEX or IMG becomes opaque for standalone viewing.</summary>
    internal static Ps2TexResult Parse(byte[] data, bool fixAllZeroAlpha)
    {
        try
        {
            // The PSP builds ship deliberate 4-byte all-zero placeholder files
            // (4,210 of Remix's 5,450 .tex.psp; all 599 P8 PSP .tex.psp).
            // They are authored empties, not errors.
            if (data.Length == 4 && BitConverter.ToUInt32(data, 0) == 0)
            {
                return new Ps2TexResult([]);
            }

            if (data.Length < 8)
            {
                return Ps2TexResult.Fail("File too small");
            }

            var version = BitConverter.ToUInt32(data, 0);

            // PSP IMG uses the same GE payload under version 2 (Remix) and
            // version 4 (Project 8). Known build words distinguish both from
            // the PS2 formats that reuse those version numbers.
            if (PspImgFile.IsPspImg(data))
            {
                return PspImgFile.Parse(data);
            }

            // Version 4 is shared between THUG TEX dictionaries and THAW IMG files.
            if (IsThawImg(data))
            {
                return ParseThawImg(data, fixAllZeroAlpha);
            }

            return version switch
            {
                2 => Ps2ImgV2File.Parse(data, fixAllZeroAlpha),
                3 or 4 or 5 => ParseTex(data, (int)version, fixAllZeroAlpha),
                0x0016 => RwTxdFile.Parse(data), // RenderWare TXD (THPS3 PS2)
                _ => Ps2TexResult.Fail($"Unsupported version {version} (expected 2-5)")
            };
        }
        catch (Exception ex)
        {
            return Ps2TexResult.Fail(ex.Message);
        }
    }

    /// <summary>
    ///     Returns a human-readable description of a pixel storage mode.
    /// </summary>
    public static string DescribePsm(uint psm)
    {
        return Ps2TexPixelDecoder.DescribePsm(psm);
    }

    /// <summary>
    ///     Saves all parsed textures to PNG files in the output directory.
    ///     Returns the number of textures written.
    /// </summary>
    public static int SaveAllAsPng(Ps2TexResult result, string outputDir, string stem)
    {
        if (!result.Success)
        {
            return 0;
        }

        var count = 0;
        foreach (var tex in result.Textures)
        {
            if (tex.Pixels == null)
            {
                continue;
            }

            var name = tex.Name ?? QbKey.QbKey.TryResolve(tex.Checksum) ?? $"{tex.Checksum:X8}";
            var path = Path.Combine(outputDir, stem, $"{name}.png");
            ImageWriter.WritePng(path, tex.Width, tex.Height, tex.Pixels);
            count++;
        }

        return count;
    }

    /// <summary>
    ///     Detects the THAW IMG format by checking version 4 and the constant 97 at offset 0x38
    ///     and minimum file size of 96 bytes (the fixed header size).
    /// </summary>
    internal static bool IsThawImg(byte[] data)
    {
        return data.Length >= 96 && BitConverter.ToUInt32(data, 0) == 4
                                 && BitConverter.ToUInt32(data, 0x38) == 97;
    }

    /// <summary>
    ///     Parses a THAW .img.ps2 single-texture file (version 4).
    ///     96-byte header with embedded GS TEX0 register, followed by GIF A+D transfer blocks
    ///     and pixel data. PSMs: PSMT4, PSMT8, PSMCT16, PSMCT32.
    ///     Layout: Header(96) + [CLUT_GIF(96) + palette + TEX_GIF(96)] + pixel_data.
    /// </summary>
    private static Ps2TexResult ParseThawImg(byte[] data, bool fixAllZeroAlpha)
    {
        if (data.Length < 96)
        {
            return Ps2TexResult.Fail("THAW IMG too small");
        }

        var checksum = BitConverter.ToUInt32(data, 0x04);
        var dataRegionSize = BitConverter.ToUInt32(data, 0x14);
        var clutGifFlag = BitConverter.ToUInt32(data, 0x18);
        var pixelDataSize = BitConverter.ToUInt32(data, 0x1C);

        // Parse GS TEX0 register at offset 0x30 (8 bytes) for texture format
        var tex0 = BitConverter.ToUInt64(data, 0x30);
        var psm = (uint)((tex0 >> 20) & 0x3F);
        var tw = (int)((tex0 >> 26) & 0xF);
        var th = (int)((tex0 >> 30) & 0xF);
        var cpsm = (uint)((tex0 >> 51) & 0xF);

        if (!Ps2TexPixelDecoder.IsValidPsm(psm))
        {
            return Ps2TexResult.Fail($"Invalid PSM 0x{psm:X2} in THAW IMG TEX0");
        }

        // Actual image dimensions from packed u16 pair at offset 0x48 (may be non-power-of-2)
        var origWidth = (int)BitConverter.ToUInt16(data, 0x48);
        var origHeight = (int)BitConverter.ToUInt16(data, 0x4A);

        // Resolve pixel buffer dimensions (orig vs VRAM-padded)
        var vramWidth = tw > 0 ? 1 << tw : origWidth;
        var vramHeight = th > 0 ? 1 << th : origHeight;
        var bpp = Ps2TexPixelDecoder.GetBitsPerPixel(psm);
        var (width, height) = ResolveThawDimensions(
            origWidth, origHeight, vramWidth, vramHeight, bpp, pixelDataSize);

        // Read CLUT and pixel data
        var clut = ReadThawClut(data, psm, clutGifFlag, dataRegionSize);

        var pixelOffset = 0x60 + (int)dataRegionSize;
        if (pixelOffset + pixelDataSize > data.Length)
        {
            return Ps2TexResult.Fail($"Pixel data truncated: need {pixelOffset + pixelDataSize}, have {data.Length}");
        }

        var texBytes = Math.Min(width * height * bpp / 8, (int)pixelDataSize);
        ReadOnlySpan<byte> texData = data.AsSpan(pixelOffset, texBytes);

        // For non-POT textures: pixel data is stored at VRAM-padded stride (width) but only
        // origWidth×origHeight pixels are valid. De-stride the raw pixel data BEFORE decoding
        // so that DecodePixels (which flips vertically) works on the correct dimensions.
        if ((width > origWidth || height > origHeight)
            && origWidth > 0 && origHeight > 0 && origWidth <= width && origHeight <= height)
        {
            texData = DestridePixelData(texData, width, height, origWidth, origHeight, bpp);
            width = origWidth;
            height = origHeight;
        }

        var pixels = Ps2TexPixelDecoder.DecodePixels(texData, width, height, psm, cpsm, clut, fixAllZeroAlpha: fixAllZeroAlpha);
        if (pixels == null)
        {
            return Ps2TexResult.Fail("Failed to decode THAW IMG pixel data");
        }

        return new Ps2TexResult([new Ps2Texture(checksum, width, height, psm, cpsm, pixels)]);
    }

    /// <summary>
    ///     Resolves pixel buffer dimensions for THAW IMG. Non-POT textures (loadscreens, cutscenes)
    ///     may store pixel data at orig or VRAM-padded dimensions.
    /// </summary>
    private static (int Width, int Height) ResolveThawDimensions(
        int origW, int origH, int vramW, int vramH, int bpp, uint pixelDataSize)
    {
        var origBytes = origW * origH * bpp / 8;
        if (origBytes == pixelDataSize)
        {
            return (origW, origH);
        }

        var vramBytes = vramW * vramH * bpp / 8;
        if (vramBytes == pixelDataSize)
        {
            return (vramW, vramH);
        }

        // Fallback: prefer orig if available
        return (origW > 0 ? origW : vramW, origH > 0 ? origH : vramH);
    }

    /// <summary>
    ///     Reads CLUT (palette) data from between the two GIF A+D blocks in a THAW IMG file.
    ///     THAW IMG CLUTs are stored in GS VRAM order (pre-swizzled for GIF transfer upload).
    ///     For PSMT8 (256 entries), applies CSM1 unswizzle: within each group of 32 entries,
    ///     entries 8-15 and 16-23 are swapped. PSMT4 (16 entries) has no CLUT swizzle.
    /// </summary>
    private static byte[]? ReadThawClut(byte[] data, uint psm, uint clutGifFlag, uint dataRegionSize)
    {
        if (Ps2TexPixelDecoder.GetPaletteSize(psm) == 0 || clutGifFlag == 0)
        {
            return null;
        }

        // CLUT data sits between two 96-byte GIF blocks within the data region
        var paletteBytes = (int)dataRegionSize - 192;
        var paletteOffset = 0x60 + 96; // after first GIF A+D + IMAGE tag
        if (paletteBytes <= 0 || paletteOffset + paletteBytes > data.Length)
        {
            return null;
        }

        var clut = new byte[paletteBytes];
        Array.Copy(data, paletteOffset, clut, 0, paletteBytes);

        // PSMT8 CLUTs need CSM1 unswizzle (GS VRAM stores entries in interleaved order).
        // TEX files store CLUTs in sequential order (engine swizzles before upload), but
        // THAW IMG files have pre-swizzled CLUTs for direct GIF transfer to VRAM.
        if (psm == Ps2TexPixelDecoder.PSMT8)
        {
            UnswizzleClutCsm1(clut, paletteBytes / 256);
        }

        return clut;
    }

    /// <summary>
    ///     Applies CSM1 CLUT unswizzle for PSMT8 (256 entries).
    ///     Within each group of 32 entries, swaps entries at positions 8-15 with 16-23.
    ///     This reverses the PS2 GS VRAM interleave for 256-entry palettes.
    /// </summary>
    private static void UnswizzleClutCsm1(byte[] clut, int entrySize)
    {
        for (var group = 0; group < 8; group++)
        {
            for (var i = 0; i < 8; i++)
            {
                var posA = (group * 32 + 8 + i) * entrySize;
                var posB = (group * 32 + 16 + i) * entrySize;
                if (posA + entrySize > clut.Length || posB + entrySize > clut.Length)
                {
                    return;
                }

                for (var j = 0; j < entrySize; j++)
                {
                    (clut[posA + j], clut[posB + j]) = (clut[posB + j], clut[posA + j]);
                }
            }
        }
    }

    /// <summary>
    ///     Extracts origW×origH raw pixel data from a VRAM-padded buffer with stride=srcW.
    ///     PS2 stores textures bottom-up, so for non-POT images the actual content occupies the
    ///     LAST origH rows of the srcH-tall VRAM buffer (bottom of the texture = end of file data).
    ///     Operates on raw indexed/direct pixel data (before RGBA decoding and vertical flip).
    /// </summary>
    private static byte[] DestridePixelData(ReadOnlySpan<byte> src, int srcW, int srcH,
        int origW, int origH, int bpp)
    {
        var srcStride = srcW * bpp / 8;
        var dstStride = origW * bpp / 8;
        var startRow = srcH - origH; // image is at the bottom of the VRAM buffer
        var dst = new byte[dstStride * origH];
        for (var y = 0; y < origH; y++)
        {
            src.Slice((startRow + y) * srcStride, dstStride).CopyTo(dst.AsSpan(y * dstStride, dstStride));
        }

        return dst;
    }

    /// <summary>
    ///     Parses a TEX dictionary file (versions 3-5).
    /// </summary>
    private static Ps2TexResult ParseTex(byte[] data, int version, bool fixAllZeroAlpha)
    {
        var offset = 4; // skip version
        if (offset + 4 > data.Length)
        {
            return Ps2TexResult.Fail("Truncated header");
        }

        var numGroups = ReadU32(data, ref offset);
        if (numGroups > 1000)
        {
            return Ps2TexResult.Fail($"Invalid group count {numGroups}");
        }

        uint totalTextures = 0;
        if (version >= 3)
        {
            totalTextures = ReadU32(data, ref offset); // informational when groups are present
        }

        if (numGroups == 0 && totalTextures != 0)
        {
            return Ps2TexResult.Fail($"Invalid total texture count {totalTextures} for zero groups");
        }

        var textures = new List<Ps2Texture>();

        for (var g = 0; g < numGroups; g++)
        {
            var groupHeaderSize = version >= 4 ? 16 : 12;
            if (offset > data.Length - groupHeaderSize)
            {
                return Ps2TexResult.Fail($"Truncated group header at group {g}");
            }

            ReadU32(data, ref offset); // groupChecksum
            var groupFlags = version >= 2 ? ReadU32(data, ref offset) : 0;

            if (version >= 4)
            {
                offset += 4; // skip groupPriority (float)
            }

            var numTextures = ReadU32(data, ref offset);
            if (numTextures > 10000)
            {
                return Ps2TexResult.Fail($"Invalid texture count {numTextures} in group {g}");
            }

            for (var t = 0; t < numTextures; t++)
            {
                var textureHeaderSize = version >= 5 ? 28 : 24;
                if (offset > data.Length - textureHeaderSize)
                {
                    return Ps2TexResult.Fail($"Truncated texture header at group {g}, texture {t}");
                }

                if (version >= 5)
                {
                    ReadU32(data, ref offset); // per-texture flags
                }

                var checksum = ReadU32(data, ref offset);
                var tw = ReadU32(data, ref offset);
                var th = ReadU32(data, ref offset);

                // TW=0xFFFFFFFF means skip
                if (tw == 0xFFFFFFFF)
                {
                    continue;
                }

                if (tw > 11 || th > 11)
                {
                    return Ps2TexResult.Fail($"Invalid dimensions TW={tw} TH={th}");
                }

                var psm = ReadU32(data, ref offset);
                var cpsm = ReadU32(data, ref offset);
                var mxlRaw = (int)ReadU32(data, ref offset);

                var width = (int)(1u << (int)tw);
                var height = (int)(1u << (int)th);

                // Duplicate texture reference (negative MXL = bit 31 set = shares data with another texture)
                if (mxlRaw < 0)
                {
                    textures.Add(new Ps2Texture(checksum, width, height, psm, cpsm, null));
                    continue;
                }

                // Upper bits of MXL are flags; lower bits = mip level count
                var gsSwizzled = (mxlRaw & MxlFlagGsSwizzled) != 0;
                var mxl = mxlRaw & 0xFF;

                // Align to 16 bytes
                offset = Align16(offset);

                var pixels = ReadTextureData(data, ref offset, width, height, psm, cpsm, mxl, gsSwizzled, fixAllZeroAlpha);
                textures.Add(new Ps2Texture(checksum, width, height, psm, cpsm, pixels));
            }

            offset += GetGroupTailSize(groupFlags);
        }

        return new Ps2TexResult(textures);
    }

    /// <summary>
    ///     Reads CLUT + pixel data and returns decoded RGBA pixels.
    ///     Only reads mip level 0 (full resolution).
    /// </summary>
    private static byte[]? ReadTextureData(byte[] data, ref int offset, int width, int height,
        uint psm, uint cpsm, int mxl, bool gsSwizzled, bool fixAllZeroAlpha)
    {
        try
        {
            byte[]? clut = null;
            var paletteSize = Ps2TexPixelDecoder.GetPaletteSize(psm);

            if (paletteSize > 0)
            {
                var clutBpp = Ps2TexPixelDecoder.GetBitsPerPixel(cpsm);
                var clutBytes = paletteSize * clutBpp / 8;
                if (offset + clutBytes > data.Length)
                {
                    return null;
                }

                clut = new byte[clutBytes];
                Array.Copy(data, offset, clut, 0, clutBytes);
                offset += clutBytes;

                // Note: the engine applies CSM1 CLUT swizzle (texture.cpp:503) to rearrange
                // entries for GS VRAM upload, but file pixel indices are sequential (CSM0).
                // For extraction, we use the CLUT as-is -- no swizzle needed.

                // Align after CLUT
                offset = Align16(offset);
            }

            // Read mip level 0 only
            var bpp = Ps2TexPixelDecoder.GetBitsPerPixel(psm);
            var texBytes = width * height * bpp / 8;
            if (offset + texBytes > data.Length)
            {
                return null;
            }

            ReadOnlySpan<byte> texData = data.AsSpan(offset, texBytes);
            offset += texBytes;

            // Skip remaining mip levels
            for (var m = 1; m <= mxl; m++)
            {
                var mipW = Math.Max(1, width >> m);
                var mipH = Math.Max(1, height >> m);
                var mipBytes = mipW * mipH * bpp / 8;
                offset += mipBytes;
            }

            // THUG2+ stores paletted pixel data in PS2 GS VRAM tiled layout (MXL bit 30).
            // Un-swizzle to linear scan-line order before decoding.
            if (gsSwizzled)
            {
                if (psm == Ps2TexPixelDecoder.PSMT8)
                {
                    texData = Ps2TexSwizzle.UnswizzlePsmt8(texData, width, height);
                }
                else if (psm == Ps2TexPixelDecoder.PSMT4)
                {
                    texData = Ps2TexSwizzle.UnswizzlePsmt4(texData, width, height);
                }
            }

            return Ps2TexPixelDecoder.DecodePixels(texData, width, height, psm, cpsm, clut, fixAllZeroAlpha: fixAllZeroAlpha);
        }
        catch
        {
            return null;
        }
    }

    private static uint ReadU32(byte[] data, ref int offset)
    {
        var val = BitConverter.ToUInt32(data, offset);
        offset += 4;
        return val;
    }

    private static int Align16(int offset)
    {
        return (offset + 15) & ~15;
    }
}
