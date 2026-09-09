using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Texture.N64;

/// <summary>
///     N64 texture decoding for the Edge of Reality ports (THPS1/2/3 +
///     Spider-Man), RE'd 2026-08-05 against the PS1 builds' art (the N64
///     controller-glyph and deck-art records render pixel-faithful; the
///     s2ddi02t "hue" mystery was authored variant art, tagged by a hex
///     recolor id in the name field). Two record kinds ship in carved .z64
///     trees:
///     DICTIONARY RECORD (.tex.n64, the global texture banks): 32-byte
///     NUL-padded name + BE u16 width/height at +0x20 + BE u16 format word at
///     +0x26 — high byte = G_IM_FMT (0 RGBA, 2 CI, 3 IA, 4 I), low byte =
///     bits per texel (0x04/0x08/0x10; 0x14 is RGBA16 plus a full-resolution
///     4bpp auxiliary alpha/coverage plane) — + BE u16
///     dataSize at +0x2A + PIXEL DATA AT +0x3F: the header is 63 bytes, and
///     the whole record is BIG-endian (native N64) with no per-field
///     endianness exceptions. That one-byte start was pinned 2026-08-05 from
///     a user striping report (biglight): decoding from +0x40 shifts every
///     row a byte late, which is invisible on even rows (the image just
///     shifts) but misphases the odd-row half-swap grid, exchanging 2-texel
///     slivers at every 32-bit group seam — and the SAME off-by-one had
///     already surfaced twice wearing other masks ("little-endian" 16-bit
///     texels = BE read a byte late borrowing the neighbour's high byte, and
///     the "one byte early" palette = the correctly-aligned palette at
///     0x3F+dataSize). The skater-photo speckle previously attributed to
///     authored dither was this bug too — one defect, four symptoms. Rows
///     pad to whole 64-bit TMEM words (the source of the corpus's "odd"
///     bytes-per-pixel ratios); except for the 0x14 auxiliary plane, dataSize
///     beyond stride*height is the mip chain. ODD ROWS store the two 32-bit
///     halves of each 64-bit TMEM word SWAPPED (texel x ^= 32/bpp) — the RDP
///     interleave baked into storage, on the 0x3F-based byte grid. Texels
///     and CI4 palette entries are BE u16 RGBA5551 (R bits 15-11, A bit 0);
///     the palette (16 entries, 32 bytes) sits at 0x3F+dataSize; IA8 = I4+A4
///     nibbles; IA4 = I3+A1; I4/I8 replicate intensity to every RGBA channel.
///     IMAGE RECORD (.img.n64, fullscreen CI8 banks): a 3-slot sub-file
///     table {28-byte header (BE magic 0x00080410, BE constant 3, BE
///     width/height/paletteColors/stride/0), palette of BE u16 RGBA5551,
///     linear top-down CI8 pixels}. A different writer from the dictionary:
///     table-addressed, no row swizzle, no off-by-one.
/// </summary>
public static class N64TexFile
{
    public enum N64TextureRenderClass
    {
        Unspecified,
        Opaque,
        TextureCoverage,
        Translucent
    }

    /// <summary>
    ///     The RDP <c>G_SETTILE</c> <c>cmS</c>/<c>cmT</c> field, whose two bits
    ///     are <c>G_TX_MIRROR</c> (1) and <c>G_TX_CLAMP</c> (2); 0 is
    ///     <c>G_TX_WRAP</c>. The dictionary record stores the authored value
    ///     verbatim, one byte per axis.
    /// </summary>
    public enum N64TextureWrap
    {
        Repeat = 0,
        Mirror = 1,
        Clamp = 2
    }

    // 63-byte dictionary header: pixel data starts one byte before the
    // "round" 0x40 (see the class comment for the off-by-one saga).
    private const int DictPayloadOffset = 0x3F;
    private const uint ImageMagic = 0x00080410;

    public static bool IsN64Texture(ReadOnlySpan<byte> data)
    {
        return IsImageRecord(data) || IsDictionaryRecord(data);
    }

    public static N64Texture Decode(byte[] data)
    {
        if (IsImageRecord(data))
        {
            return DecodeImageRecord(data);
        }

        if (IsDictionaryRecord(data))
        {
            return DecodeDictionaryRecord(data);
        }

        throw new InvalidDataException("Not an N64 texture record");
    }

    /// <summary>
    ///     Decodes to {stem}.png. The stem comes from the input FILE name
    ///     (already uniqued by the carver) — re-deriving it from the embedded
    ///     name would collapse the carver's ~slot dedupes into overwrites.
    /// </summary>
    public static string ConvertToPng(string inputPath, string outputDir)
    {
        return N64TextureOutput.ConvertToPngLevels(inputPath, outputDir)[0];
    }

    // ---- dictionary records -------------------------------------------------

    public static bool IsDictionaryRecord(ReadOnlySpan<byte> data)
    {
        if (data.Length < DictPayloadOffset + 1)
        {
            return false;
        }

        var nul = data[..32].IndexOf((byte)0);
        if (nul < 2)
        {
            return false;
        }

        for (var i = 0; i < nul; i++)
        {
            if (data[i] < 0x20 || data[i] > 0x7E)
            {
                return false;
            }
        }

        var width = BinaryPrimitives.ReadUInt16BigEndian(data[0x20..]);
        var height = BinaryPrimitives.ReadUInt16BigEndian(data[0x22..]);
        if (width is < 1 or > 1024 || height is < 1 or > 1024)
        {
            return false;
        }

        var dataSize = BinaryPrimitives.ReadUInt16BigEndian(data[0x2A..]);
        if (!TryGetPixelLayout(data, width, height, out var format, out _))
        {
            return false;
        }

        // CI4 records require a 16-entry, big-endian RGBA5551 palette after
        // the declared pixel payload. Include it in the recognition boundary
        // so a probe cannot accept a record that DecodeDictionaryRecord must
        // subsequently reject. Use long arithmetic to keep the range check
        // safe if the on-disk field widths ever grow.
        var requiredLength = (long)DictPayloadOffset + dataSize + (format == 2 ? 32 : 0);
        return requiredLength <= data.Length;
    }

    public static N64Texture DecodeDictionaryRecord(byte[] data)
    {
        var span = data.AsSpan();
        var nul = span[..32].IndexOf((byte)0);
        var name = nul > 0 ? Encoding.ASCII.GetString(data, 0, nul) : null;
        var width = BinaryPrimitives.ReadUInt16BigEndian(span[0x20..]);
        var height = BinaryPrimitives.ReadUInt16BigEndian(span[0x22..]);
        var dataSize = BinaryPrimitives.ReadUInt16BigEndian(span[0x2A..]);
        var formatWord = BinaryPrimitives.ReadUInt16BigEndian(span[0x26..]);
        var renderFlags = BinaryPrimitives.ReadUInt32BigEndian(span[0x2F..]);
        if (!TryGetPixelLayout(span, width, height, out var format, out var bitsPerTexel))
        {
            throw new InvalidDataException($"Unknown N64 texture format word 0x{formatWord:X4}");
        }

        // Rows pad to whole 64-bit TMEM words (verified against the PS1
        // original of a width-24 CI4 record: 32-bit padding scrambles it,
        // 8-byte padding reproduces the art). A canonical mip interpretation
        // is accepted only when its complete level prefix consumes dataSize;
        // format 0x0014's auxiliary plane is classified separately below.
        var texelsPerWord = 32 / bitsPerTexel;
        var strideBytes = ((width * bitsPerTexel + 7) / 8 + 7) & ~7;
        if (DictPayloadOffset + dataSize > data.Length
            || strideBytes * height > dataSize)
        {
            throw new InvalidDataException(
                $"N64 texture {name}: {width}x{height}@{bitsPerTexel}bpp exceeds dataSize {dataSize}");
        }

        var hasAuxiliaryPlane = formatWord == 0x0014;
        var plan = PlanStoredLevels(width, height, bitsPerTexel, dataSize, hasAuxiliaryPlane);

        var palette = format == 2
            ? ReadPalette(span, DictPayloadOffset + dataSize)
            : null;

        var levels = new List<N64MipLevel>();
        foreach (var layout in plan.Levels)
        {
            var levelSize = layout.StrideBytes * layout.Height;
            var pixels = span.Slice(DictPayloadOffset + layout.Offset, levelSize);
            var rgba = DecodeLevel(
                pixels,
                layout.Width,
                layout.Height,
                layout.StrideBytes,
                texelsPerWord,
                format,
                bitsPerTexel,
                palette);
            levels.Add(new N64MipLevel(layout.Level, layout.Width, layout.Height, rgba));
        }

        // The top-level bounds check above guarantees at least one level.
        var top = levels[0];
        return new N64Texture(
            name,
            width,
            height,
            FormatName(format, bitsPerTexel),
            top.Rgba,
            levels)
        {
            UndecodedPayloadByteCount = plan.UndecodedPayloadByteCount,
            HasAuxiliaryPlane = hasAuxiliaryPlane,
            WrapS = ToWrap(span[0x2C]),
            WrapT = ToWrap(span[0x2D]),
            RenderClass = span[0x2E] == 0xFF
                ? (renderFlags & 3) switch
                {
                    1 => N64TextureRenderClass.TextureCoverage,
                    3 => N64TextureRenderClass.Translucent,
                    _ => N64TextureRenderClass.Opaque
                }
                : N64TextureRenderClass.Unspecified
        };
    }

    private static StoredLevelPlan PlanStoredLevels(
        int width,
        int height,
        int bitsPerTexel,
        int dataSize,
        bool hasAuxiliaryPlane)
    {
        var topStride = ((width * bitsPerTexel + 7) / 8 + 7) & ~7;
        var top = new StoredLevelLayout(0, width, height, topStride, 0);
        if (hasAuxiliaryPlane)
        {
            // 0x0014 is not a 16bpp mip flag. Across all 69 corpus records its
            // remaining bytes are an aligned, full-resolution 4bpp plane; the
            // verified RGBA16 top still uses the canonical 16bpp stride.
            return new StoredLevelPlan([top], dataSize - topStride * height);
        }

        var canonical = new List<StoredLevelLayout>();
        var level = 0;
        var levelWidth = width;
        var levelHeight = height;
        var offset = 0;
        while (true)
        {
            var stride = ((levelWidth * bitsPerTexel + 7) / 8 + 7) & ~7;
            var size = stride * levelHeight;
            if (offset + size > dataSize)
            {
                break;
            }

            canonical.Add(new StoredLevelLayout(level, levelWidth, levelHeight, stride, offset));
            offset += size;
            if (offset == dataSize)
            {
                return new StoredLevelPlan(canonical, 0);
            }

            if (levelWidth == 1 && levelHeight == 1)
            {
                break;
            }

            levelWidth = Math.Max(1, levelWidth / 2);
            levelHeight = Math.Max(1, levelHeight / 2);
            level++;
        }

        // Any partial prefix is ambiguous. Keep the verified top-level framing
        // and report all bytes beyond it, but do not expose an inferred lower
        // level unless the whole payload agrees.
        return new StoredLevelPlan([top], dataSize - top.StrideBytes * top.Height);
    }

    private static byte[] DecodeLevel(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int strideBytes,
        int texelsPerWord,
        int format,
        int bitsPerTexel,
        byte[]? palette)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * strideBytes, strideBytes);
            // Odd rows swap the two 32-bit halves of each 64-bit word; the
            // 8-byte stride guarantees the partner texel is always in-row.
            var swap = (y & 1) != 0 ? texelsPerWord : 0;
            for (var x = 0; x < width; x++)
            {
                var tx = x ^ swap;
                var (r, g, b, a) = DecodeTexel(row, tx, format, bitsPerTexel, palette);
                var o = (y * width + x) * 4;
                rgba[o] = r;
                rgba[o + 1] = g;
                rgba[o + 2] = b;
                rgba[o + 3] = a;
            }
        }

        return rgba;
    }

    private static bool TryGetPixelLayout(ReadOnlySpan<byte> data, int width, int height, out int format,
        out int bitsPerTexel)
    {
        var word = BinaryPrimitives.ReadUInt16BigEndian(data[0x26..]);
        format = word >> 8;
        bitsPerTexel = (word & 0xFF) >= 0x10 ? 16 : word & 0xFF;
        _ = width;
        _ = height;
        return (format, bitsPerTexel) is (0, 16) or (2, 4) or (3, 4) or (3, 8) or (4, 4) or (4, 8);
    }

    private static (byte R, byte G, byte B, byte A) DecodeTexel(
        ReadOnlySpan<byte> row,
        int x,
        int format,
        int bitsPerTexel,
        byte[]? palette)
    {
        switch (format, bitsPerTexel)
        {
            case (0, 16): // RGBA16, BE u16 5551
                {
                    var v = (ushort)((row[x * 2] << 8) | row[x * 2 + 1]);
                    return Rgba5551(v);
                }
            case (2, 4): // CI4 against the 16-entry palette (BE pairs)
                {
                    var index = Nibble(row, x);
                    var v = (ushort)((palette![index * 2] << 8) | palette[index * 2 + 1]);
                    return Rgba5551(v);
                }
            case (3, 4): // IA4 = I3 + A1
                {
                    var v = Nibble(row, x);
                    var i = (byte)((v >> 1) * 255 / 7);
                    return (i, i, i, (byte)((v & 1) * 255));
                }
            case (3, 8): // IA8 = I4 + A4
                {
                    var v = row[x];
                    var i = (byte)((v >> 4) * 17);
                    return (i, i, i, (byte)((v & 0xF) * 17));
                }
            case (4, 4): // I4
                {
                    var i = (byte)(Nibble(row, x) * 17);
                    return (i, i, i, i);
                }
            case (4, 8): // I8
                {
                    var i = row[x];
                    return (i, i, i, i);
                }
            default:
                throw new InvalidDataException($"Unhandled N64 texel format ({format},{bitsPerTexel})");
        }
    }

    private static byte Nibble(ReadOnlySpan<byte> row, int x)
    {
        var b = row[x / 2];
        return (byte)((x & 1) == 0 ? b >> 4 : b & 0xF);
    }

    private static (byte, byte, byte, byte) Rgba5551(ushort v)
    {
        return (
            (byte)(((v >> 11) & 31) * 255 / 31),
            (byte)(((v >> 6) & 31) * 255 / 31),
            (byte)(((v >> 1) & 31) * 255 / 31),
            (byte)((v & 1) * 255));
    }

    /// <summary>
    ///     CI4 palette: 16 aligned BE RGBA5551 words at payload+dataSize.
    ///     Solved 2026-08-05 against PS1 CLUT ground truth (user-reported
    ///     "solid white decodes solid blue", then the striping report that
    ///     exposed the real cause): with the payload's true 0x3F start these
    ///     are plain aligned words — the interim "one byte early" read was
    ///     the same bytes framed off the wrong base. The skven porta-potty
    ///     palette reproduces its PS1 CLUT color-for-color (brightness
    ///     re-sorted) and the l1a1 scoring digits are an exact gray ramp.
    /// </summary>
    /// <summary>
    ///     Maps a stored clamp/mirror byte. The corpus only ever stores the
    ///     three defined <c>cm</c> values, so an unknown byte is a signal the
    ///     field has been misread rather than a new mode to guess at: fall back
    ///     to the hardware default rather than inventing a wrap.
    /// </summary>
    private static N64TextureWrap ToWrap(byte value)
    {
        return value switch
        {
            1 => N64TextureWrap.Mirror,
            2 => N64TextureWrap.Clamp,
            _ => N64TextureWrap.Repeat
        };
    }

    private static byte[] ReadPalette(ReadOnlySpan<byte> data, int offset)
    {
        if (offset + 32 > data.Length)
        {
            throw new InvalidDataException("N64 CI4 record is missing its palette");
        }

        return data.Slice(offset, 32).ToArray();
    }

    private static string FormatName(int format, int bitsPerTexel)
    {
        return (format, bitsPerTexel) switch
        {
            (0, 16) => "RGBA16",
            (2, 4) => "CI4",
            (3, 4) => "IA4",
            (3, 8) => "IA8",
            (4, 4) => "I4",
            (4, 8) => "I8",
            _ => $"({format},{bitsPerTexel})"
        };
    }

    // ---- image records ------------------------------------------------------

    public static bool IsImageRecord(ReadOnlySpan<byte> data)
    {
        return TryReadImageHeader(data, out _, out _, out _, out _, out _, out _);
    }

    public static N64Texture DecodeImageRecord(byte[] data)
    {
        if (!TryReadImageHeader(data, out var width, out var height, out var colors,
                out var stride, out var paletteOffset, out var pixelOffset))
        {
            throw new InvalidDataException("Not an N64 image record");
        }

        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = data[pixelOffset + y * stride + x];
                var o = paletteOffset + Math.Min(index, colors - 1) * 2;
                var v = (ushort)((data[o] << 8) | data[o + 1]); // image palettes are BE
                var (r, g, b, a) = Rgba5551(v);
                var p = (y * width + x) * 4;
                rgba[p] = r;
                rgba[p + 1] = g;
                rgba[p + 2] = b;
                rgba[p + 3] = a;
            }
        }

        return new N64Texture(null, width, height, "CI8", rgba);
    }

    private static bool TryReadImageHeader(
        ReadOnlySpan<byte> data,
        out int width,
        out int height,
        out int colors,
        out int stride,
        out int paletteOffset,
        out int pixelOffset)
    {
        width = height = colors = stride = paletteOffset = pixelOffset = 0;
        if (data.Length < 4 + 4 * 4 + 28)
        {
            return false;
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(data) != 3)
        {
            return false;
        }

        Span<int> offsets = stackalloc int[4];
        for (var k = 0; k < 4; k++)
        {
            offsets[k] = BinaryPrimitives.ReadInt32BigEndian(data[(4 + 4 * k)..]);
            if (offsets[k] < 0 || offsets[k] > data.Length || (k > 0 && offsets[k] < offsets[k - 1]))
            {
                return false;
            }
        }

        // Match the payload-table shape used by the carver. Three records have
        // a 20-byte offset table, with one observed/aligned variant allowing an
        // extra four bytes before the first payload and at most eight tail bytes.
        if (offsets[0] is not (20 or 24) || data.Length - offsets[3] > 8)
        {
            return false;
        }

        if (offsets[1] - offsets[0] != 28)
        {
            return false;
        }

        var header = data[offsets[0]..];
        if (BinaryPrimitives.ReadUInt32BigEndian(header) != ImageMagic)
        {
            return false;
        }

        width = BinaryPrimitives.ReadInt32BigEndian(header[8..]);
        height = BinaryPrimitives.ReadInt32BigEndian(header[12..]);
        colors = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        stride = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        paletteOffset = offsets[1];
        pixelOffset = offsets[2];
        return width is >= 1 and <= 1024
               && height is >= 1 and <= 1024
               && colors is >= 1 and <= 256
               && stride >= width
               && offsets[2] - offsets[1] >= colors * 2
               && (long)offsets[3] - offsets[2] >= (long)stride * height;
    }

    private readonly record struct StoredLevelLayout(
        int Level,
        int Width,
        int Height,
        int StrideBytes,
        int Offset);

    private readonly record struct StoredLevelPlan(
        IReadOnlyList<StoredLevelLayout> Levels,
        int UndecodedPayloadByteCount);

    public sealed record N64MipLevel(int Level, int Width, int Height, byte[] Rgba);

    /// <summary>
    ///     A decoded N64 texture. The positional properties remain the top
    ///     level for backwards compatibility; <see cref="MipLevels" />
    ///     contains that same image at index 0 followed by every level from a
    ///     complete canonical stored chain.
    /// </summary>
    public sealed record N64Texture(string? Name, int Width, int Height, string Format, byte[] Rgba)
    {
        public N64Texture(
            string? name,
            int width,
            int height,
            string format,
            byte[] rgba,
            IReadOnlyList<N64MipLevel> mipLevels)
            : this(name, width, height, format, rgba)
        {
            MipLevels = mipLevels;
        }

        public IReadOnlyList<N64MipLevel> MipLevels { get; init; } =
            [new(0, Width, Height, Rgba)];

        /// <summary>
        ///     Bytes beyond the published levels that were deliberately left
        ///     uninterpreted. This includes the 0x0014 full-resolution 4bpp
        ///     auxiliary plane; it is not a mip level.
        /// </summary>
        public int UndecodedPayloadByteCount { get; init; }

        /// <summary>
        ///     True for format word 0x0014, whose trailing bytes are a
        ///     full-resolution 4bpp auxiliary alpha/coverage plane rather than
        ///     mips.
        /// </summary>
        public bool HasAuxiliaryPlane { get; init; }

        /// <summary>
        ///     The dictionary record's authored RDP render class when its
        ///     alpha-threshold byte is 0xFF. Low bits 1 and 3 select
        ///     textured-terrain coverage and translucent blending; 0 and 2
        ///     select the opaque surface path. Image records and the separate
        ///     custom-threshold path retain <see cref="N64TextureRenderClass.Unspecified" />.
        /// </summary>
        public N64TextureRenderClass RenderClass { get; init; }

        /// <summary>
        ///     Authored horizontal RDP clamp/mirror mode from record byte
        ///     +0x2C. Image records leave this <see cref="N64TextureWrap.Repeat" />.
        /// </summary>
        public N64TextureWrap WrapS { get; init; }

        /// <summary>
        ///     Authored vertical RDP clamp/mirror mode from record byte +0x2D.
        /// </summary>
        public N64TextureWrap WrapT { get; init; }
    }
}
