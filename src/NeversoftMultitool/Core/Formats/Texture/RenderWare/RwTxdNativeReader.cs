using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Texture.RenderWare;

/// <summary>Strictly decodes the known PS2 level-zero stream layout, preserving source components and registers.</summary>
/// <remarks>O(input bytes + decoded pixels) time and O(decoded pixels) retained memory, without source copies.
/// Each image is bounded to4096 squared; total decoded output is bounded to256MiB. Caller owns the input lifetime
/// only for this synchronous call. Cancellation or refusal publishes no partial dictionary.</remarks>
internal static class RwTxdNativeReader
{
    /// <summary>Reads one complete known dictionary without applying legacy display/export repairs.</summary>
    internal static IReadOnlyList<RwPs2NativeTexture> Read(byte[] data, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(data);
        token.ThrowIfCancellationRequested();
        var file = new Cursor(data);
        var dictionary = new Cursor(file.Chunk(RwChunkReader.RW_TEX_DICT));
        Require(file.Empty, "Trailing bytes after PS2 texture dictionary.");
        var declaration = dictionary.Chunk(RwChunkReader.RW_STRUCT);
        Require(declaration.Length == 4, "Unsupported PS2 dictionary declaration.");
        var count = BinaryPrimitives.ReadUInt16LittleEndian(declaration);
        Require(BinaryPrimitives.ReadUInt16LittleEndian(declaration[2..]) == 0, "Unsupported PS2 dictionary device declaration.");
        var textures = new List<RwPs2NativeTexture>(count);
        long retained = 0;
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            textures.Add(ReadTexture(dictionary.Chunk(RwChunkReader.RW_TEX_NATIVE), ref retained, token));
        }
        if (!dictionary.Empty)
        {
            Require(dictionary.Chunk(RwChunkReader.RW_EXTENSION).IsEmpty, "Unsupported PS2 dictionary extension.");
        }
        Require(dictionary.Empty, "Unexpected PS2 dictionary children.");
        token.ThrowIfCancellationRequested();
        return textures.AsReadOnly();
    }

    /// <summary>Decodes one raster only after all nested extents and declared level-zero storage are validated.</summary>
    private static RwPs2NativeTexture ReadTexture(ReadOnlySpan<byte> bytes, ref long retained, CancellationToken token)
    {
        var texture = new Cursor(bytes);
        var platform = texture.Chunk(RwChunkReader.RW_STRUCT);
        Require(platform.Length == 8 && platform[..4].SequenceEqual("PS2\0"u8), "Unsupported native texture platform.");
        var sampler = BinaryPrimitives.ReadUInt32LittleEndian(platform[4..]);
        var name = Name(texture.Chunk(RwChunkReader.RW_STRING));
        var mask = Name(texture.Chunk(RwChunkReader.RW_STRING));
        var raster = new Cursor(texture.Chunk(RwChunkReader.RW_STRUCT));
        var header = raster.Chunk(RwChunkReader.RW_STRUCT);
        Require(header.Length == 64, "Unsupported PS2 raster header extent.");
        var width = BinaryPrimitives.ReadInt32LittleEndian(header);
        var height = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        var depth = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        var format = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
        var version = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        var tex0 = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
        var paletteOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
        var tex1 = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
        var mip1 = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        var mip2 = BinaryPrimitives.ReadUInt64LittleEndian(header[40..]);
        var pixelSize = BinaryPrimitives.ReadInt32LittleEndian(header[48..]);
        var paletteSize = BinaryPrimitives.ReadInt32LittleEndian(header[52..]);
        Require(width is > 0 and <= 4096 && height is > 0 and <= 4096, "Unsupported PS2 raster dimensions.");
        Require(version == 0 || version == 1 && depth == 8 && width % 16 == 0 && height % 16 == 0,
            "Unsupported PS2 raster swizzle layout.");
        Require((format & 0xFF) == 4 && (format & 0x9000) == 0, "Unsupported raster type or mip declarations.");
        Require((format & 0xF00) is 0x100 or 0x500, "Unsupported PS2 source color components.");
        var paletteEntries = (depth, format & 0x6000) switch
        {
            (4, 0x4000) => 16,
            (8, 0x2000) => 256,
            _ => 0
        };
        Require(paletteEntries != 0 || depth is 16 or 32 && (format & 0x6000) == 0,
            "Unsupported PS2 pixel/palette layout.");
        var psm = (tex0 >> 20) & 63;
        Require(depth switch { 4 => psm == 0x14, 8 => psm == 0x13, 16 => psm is 2 or 10, 32 => psm == 0, _ => false },
            "PS2 TEX0 and raster depth disagree.");
        Require((1 << (int)((tex0 >> 26) & 15)) == width && (1 << (int)((tex0 >> 30) & 15)) == height,
            "PS2 TEX0 and raster dimensions disagree.");
        var oneBit = depth == 16 || paletteEntries != 0 && (format & 0xF00) == 0x100;
        Require(paletteEntries != 0 || (depth == 16 ? (format & 0xF00) == 0x100 : (format & 0xF00) == 0x500),
            "PS2 direct color format and depth disagree.");
        if (paletteEntries != 0)
        {
            var cpsm = (tex0 >> 51) & 15;
            Require(oneBit ? cpsm is 2 or 10 : cpsm == 0, "Unsupported PS2 CLUT component encoding.");
            Require(((tex0 >> 55) & 1) == 0 && ((tex0 >> 56) & 31) == 0, "Unsupported PS2 CLUT addressing.");
        }
        var count = checked(width * height);
        Require(pixelSize == checked((count * depth + 7) / 8) &&
            paletteSize == paletteEntries * (oneBit ? 2 : 4), "Incomplete or additional PS2 texture levels.");
        var payload = raster.Chunk(RwChunkReader.RW_STRUCT);
        Require(payload.Length == (long)pixelSize + paletteSize && raster.Empty, "PS2 raster data extent differs.");
        Require(texture.Chunk(RwChunkReader.RW_EXTENSION).IsEmpty && texture.Empty, "Unsupported PS2 native texture extension.");
        retained = checked(retained + count * 4L);
        Require(retained <= 256L * 1024 * 1024, "Native PS2 texture decoding exceeds its256MiB bound.");
        token.ThrowIfCancellationRequested();
        var pixels = Decode(payload[..pixelSize], payload[pixelSize..], width, height, depth, oneBit, version, token);
        return new RwPs2NativeTexture(name, mask, width, height, depth, format, version, sampler, tex0, tex1,
            mip1, mip2, paletteOffset, BinaryPrimitives.ReadUInt32LittleEndian(header[56..]),
            BinaryPrimitives.ReadUInt32LittleEndian(header[60..]), oneBit ? RwPs2TextureComponentEncoding.Rgb5A1 :
                RwPs2TextureComponentEncoding.Rgba8, pixels);
    }

    /// <summary>Copies raw color components after exact index/CSM1 unswizzling, never TEXA or display conversion.</summary>
    private static byte[] Decode(ReadOnlySpan<byte> source, ReadOnlySpan<byte> palette, int width, int height,
        int depth, bool oneBit, ushort version, CancellationToken token)
    {
        var output = new byte[checked(width * height * 4)];
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
            {
                var position = y * width + x;
                ReadOnlySpan<byte> color;
                if (depth is 4 or 8)
                {
                    var sourceIndex = position;
                    if (version == 1)
                    {
                        var block = (y & ~15) * width + (x & ~15) * 2;
                        var swap = (((y + 2) >> 2) & 1) * 4;
                        var row = (((y & ~3) >> 1) + (y & 1)) & 7;
                        sourceIndex = block + row * width * 2 + ((x + swap) & 7) * 4 + ((y >> 1) & 1) + ((x >> 2) & 2);
                    }
                    Require((uint)sourceIndex < (uint)(source.Length * (depth == 4 ? 2 : 1)), "PS2 swizzle exceeds source extent.");
                    var index = depth == 4 ? (source[sourceIndex / 2] >> ((sourceIndex & 1) * 4)) & 15 : source[sourceIndex];
                    if (depth == 8)
                    {
                        index = (index & ~24) | ((index & 8) << 1) | ((index & 16) >> 1);
                    }
                    var stride = oneBit ? 2 : 4;
                    color = palette.Slice(index * stride, stride);
                }
                else
                {
                    color = source.Slice(position * (depth / 8), depth / 8);
                }
                var destination = output.AsSpan(position * 4, 4);
                if (oneBit)
                {
                    var value = BinaryPrimitives.ReadUInt16LittleEndian(color);
                    destination[0] = (byte)(value & 31);
                    destination[1] = (byte)((value >> 5) & 31);
                    destination[2] = (byte)((value >> 10) & 31);
                    destination[3] = (byte)(value >> 15);
                }
                else
                {
                    color.CopyTo(destination);
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return output;
    }

    /// <summary>Decodes only bounded zero-terminated ASCII names and preserves the original suffix.</summary>
    private static string Name(ReadOnlySpan<byte> bytes)
    {
        var zero = bytes.IndexOf((byte)0);
        Require(zero >= 0 && bytes.Length <= 1024, "Unsupported PS2 texture name extent or termination.");
        Require(!bytes[..zero].ContainsAnyExceptInRange((byte)1, (byte)127) && !bytes[zero..].ContainsAnyExcept((byte)0),
            "Unsupported PS2 texture name encoding or padding.");
        return Encoding.ASCII.GetString(bytes[..zero]);
    }

    /// <summary>Refuses unsupported source facts without publishing a partially decoded dictionary.</summary>
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(message);
        }
    }

    /// <summary>Reads exact nested chunk boundaries without copying or retaining source bytes.</summary>
    private ref struct Cursor(ReadOnlySpan<byte> source)
    {
        private ReadOnlySpan<byte> _remaining = source;
        /// <summary>Gets whether every byte of the declared parent was consumed.</summary>
        internal readonly bool Empty => _remaining.IsEmpty;

        /// <summary>Consumes one complete known-library child.</summary>
        internal ReadOnlySpan<byte> Chunk(uint expectedType)
        {
            Require(_remaining.Length >= 12, "Truncated PS2 texture chunk header.");
            var type = BinaryPrimitives.ReadUInt32LittleEndian(_remaining);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(_remaining[4..]);
            var library = BinaryPrimitives.ReadUInt32LittleEndian(_remaining[8..]);
            Require(type == expectedType && library == 0x310 && size <= _remaining.Length - 12,
                "Unsupported PS2 texture chunk type, library or extent.");
            var result = _remaining.Slice(12, (int)size);
            _remaining = _remaining[(12 + (int)size)..];
            return result;
        }
    }
}
