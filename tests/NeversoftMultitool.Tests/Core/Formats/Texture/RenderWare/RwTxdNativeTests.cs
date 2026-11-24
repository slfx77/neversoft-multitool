using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.RenderWare;

/// <summary>Checks native source components, exact nested storage and unchanged export alpha behavior.</summary>
public sealed class RwTxdNativeTests
{
    private static readonly byte[] SourceRgba = [10, 20, 30, 0, 40, 50, 60, 64, 70, 80, 90, 128, 100, 110, 120, 255];
    private static readonly byte[] OriginalAlpha = [0, 64, 128, 255];
    private static readonly byte[] ExportAlpha = [0, 127, 255, 255];
    private static readonly byte[] FiveBitComponents = [0, 31, 1, 0, 31, 0, 30, 1];

    /// <summary>Native preparation retains raw GS alpha while the existing export route keeps its original expansion.</summary>
    [Fact]
    public void RawAlphaAndAllHeaderRegistersRemainExact()
    {
        var bytes = Dictionary(4, 1, 32, SourceRgba, []);
        var original = bytes.ToArray();
        var raster = Assert.Single(RwTxdFile.ParseNative(bytes, TestContext.Current.CancellationToken));
        Assert.Equal(RwPs2TextureComponentEncoding.Rgba8, raster.ComponentEncoding);
        Assert.Equal(SourceRgba, raster.Pixels.ToArray());
        Assert.Equal("native.png", raster.Name);
        Assert.Equal(string.Empty, raster.MaskName);
        Assert.Equal(0x1102u, raster.FilterAddressing);
        Assert.Equal(0x12345678u, raster.Tex1Low);
        Assert.Equal(0x0123456789ABCDEFUL, raster.Miptbp1);
        Assert.Equal(0xFEDCBA9876543210UL, raster.Miptbp2);
        Assert.Equal(0x1Cu, raster.PaletteOffset);
        Assert.Equal(0x800u, raster.HeaderWord56);
        Assert.Equal(0xFC0u, raster.HeaderWord60);
        Assert.Equal(Tex0(4, 1, 32), raster.Tex0);
        var legacy = RwTxdFile.Parse(bytes);
        Assert.True(legacy.Success, legacy.ErrorMessage);
        Assert.Equal(ExportAlpha, Alpha(Assert.Single(legacy.Textures).Pixels!));
        Assert.Equal(OriginalAlpha, Alpha(raster.Pixels.Span));
        Assert.Equal(original, bytes);
        Array.Fill(bytes, (byte)0);
        Assert.Equal(SourceRgba, raster.Pixels.ToArray());
    }

    /// <summary>Transparent native source pixels are not changed by the export-only all-zero-alpha heuristic.</summary>
    [Fact]
    public void AllZeroAlphaRemainsTransparentOnlyOnNativeRoute()
    {
        var bytes = Dictionary(1, 1, 32, [1, 2, 3, 0], []);
        var raster = Assert.Single(RwTxdFile.ParseNative(bytes, TestContext.Current.CancellationToken));
        Assert.Equal((byte)0, raster.Pixels.Span[3]);
        var legacy = RwTxdFile.Parse(bytes);
        Assert.True(legacy.Success, legacy.ErrorMessage);
        Assert.Equal((byte)255, Assert.Single(legacy.Textures).Pixels![3]);
    }

    /// <summary>Literal RGB5 and the alpha selector survive both direct16-bit and paletted paths.</summary>
    /// <param name="depth">The source pixel/index storage width.</param>
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(16)]
    public void FiveBitColorsAndAlphaSelectorAreNotExpanded(int depth)
    {
        var colors = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(colors, (ushort)((31 << 5) | (1 << 10)));
        BinaryPrimitives.WriteUInt16LittleEndian(colors.AsSpan(2), (ushort)(31 | (30 << 10) | 0x8000));
        byte[] palette = depth == 16 ? [] : new byte[(depth == 4 ? 16 : 256) * 2];
        if (palette.Length != 0)
        {
            colors.CopyTo(palette, 0);
        }
        byte[] pixels = depth switch { 4 => [0x10], 8 => [0, 1], _ => colors };
        var raster = Assert.Single(RwTxdFile.ParseNative(Dictionary(2, 1, depth, pixels, palette),
            TestContext.Current.CancellationToken));
        Assert.Equal(RwPs2TextureComponentEncoding.Rgb5A1, raster.ComponentEncoding);
        Assert.Equal(FiveBitComponents, raster.Pixels.ToArray());
    }

    /// <summary>Independent physical indices discriminate CSM1 palette order and version1 index unswizzling.</summary>
    /// <param name="swizzled">Whether the source uses the version1 PSMCT32 index layout.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EightBitIndicesKeepOriginalPaletteOrder(bool swizzled)
    {
        var palette = new byte[256 * 4];
        var indices = new byte[256];
        for (var index = 0; index < 256; index++)
        {
            palette[index * 4] = (byte)index;
            palette[index * 4 + 3] = 64;
            indices[index] = (byte)index;
        }
        var raster = Assert.Single(RwTxdFile.ParseNative(Dictionary(16, 16, 8, indices, palette,
            version: swizzled ? (ushort)1 : (ushort)0, palette32: true), TestContext.Current.CancellationToken));
        var result = raster.Pixels.Span;
        Assert.Equal(RwPs2TextureComponentEncoding.Rgba8, raster.ComponentEncoding);
        Assert.Equal((byte)0, result[0]);
        Assert.Equal((byte)(swizzled ? 4 : 1), result[4]);
        Assert.Equal((byte)(swizzled ? 16 : 2), result[8]);
        Assert.Equal((byte)(swizzled ? 9 : 32), result[16 * 2 * 4]);
        Assert.Equal((byte)64, result[3]);
    }

    /// <summary>Malformed and unsupported native declarations cannot become a partial or repaired dictionary.</summary>
    /// <param name="variant">The independently changed field or enclosing boundary.</param>
    [Theory]
    [InlineData("file-truncated")]
    [InlineData("parent-short")]
    [InlineData("header-extra")]
    [InlineData("pixels-short")]
    [InlineData("extra-level")]
    [InlineData("version")]
    [InlineData("tex0-depth")]
    [InlineData("tex0-dimensions")]
    [InlineData("format565")]
    [InlineData("mip-flag")]
    [InlineData("library")]
    public void UnsupportedOrIncompleteStorageRefuses(string variant)
    {
        var pixels = variant == "pixels-short" ? SourceRgba[..^1] : SourceRgba;
        var bytes = Dictionary(4, 1, 32, pixels, []);
        const int header = 124; // Dictionary12 + struct16 + native12 + platform20 + name24 + mask16 + raster12 + header12.
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(header)));
        if (variant == "file-truncated")
        {
            bytes = bytes[..^1];
        }
        else if (variant == "parent-short")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)bytes.Length - 13);
        }
        else if (variant == "header-extra")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(header - 8), 65);
        }
        else if (variant == "extra-level")
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(header + 48), 20);
        }
        else if (variant == "version")
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(header + 14), 2);
        }
        else if (variant == "tex0-depth")
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(header + 16), Tex0(4, 1, 16));
        }
        else if (variant == "tex0-dimensions")
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(header + 16), Tex0(8, 1, 32));
        }
        else if (variant == "format565")
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(header + 12), 0x0204);
        }
        else if (variant == "mip-flag")
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(header + 12), 0x8504);
        }
        else if (variant == "library")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 0x34000);
        }
        Assert.Throws<InvalidDataException>(() => RwTxdFile.ParseNative(bytes, TestContext.Current.CancellationToken));
    }

    /// <summary>Pre-cancellation escapes distinctly from malformed data and publishes no raster.</summary>
    [Fact]
    public void CancellationIsNotConvertedToAnEmptyResult()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => RwTxdFile.ParseNative(
            Dictionary(4, 1, 32, SourceRgba, []), cancellation.Token));
    }

    /// <summary>Reads output alpha lanes without reimplementing any raster mapping.</summary>
    private static byte[] Alpha(ReadOnlySpan<byte> bytes)
    {
        var result = new byte[bytes.Length / 4];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = bytes[index * 4 + 3];
        }
        return result;
    }

    [Theory]
    [InlineData(2, 21, true)]
    [InlineData(1, 21, false)]
    [InlineData(2, 20, false)]
    public void OnlyWorldsAcceptCompleteAuthoredMipChains(int maximumMip, int indexBytes, bool complete)
    {
        // PAL4 levels 8x4, 4x2, 2x1 occupy 16, 4 and 1 bytes before the CLUT.
        var indices = Enumerable.Range(0, indexBytes).Select(i => (byte)i).ToArray();
        var bytes = Dictionary(8, 4, 4, indices, new byte[32], worldMaximumMip: maximumMip);
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<InvalidDataException>(() => RwTxdFile.ParseNative(bytes, token));
        var world = new RwPs2TextureDictionary(bytes, allowWorldMipmaps: true);
        var (textures, reason) = world.Decode(token);
        if (!complete)
        {
            Assert.Empty(textures);
            Assert.Contains("Incomplete or additional PS2 texture levels", reason);
            return;
        }
        Assert.Null(reason);
        var chain = Assert.Single(textures).MipChain;
        Assert.Equal([(8, 4), (4, 2), (2, 1)], chain.Select(level => (level.Width, level.Height)));
        Assert.Equal(indices, chain.SelectMany(level => level.PackedIndices.ToArray()));
    }

    [Theory]
    [InlineData(0xFC0, 0, true)]
    [InlineData(0xFC0, 0x10002, true)]
    [InlineData(0xFB0, 0, false)]
    [InlineData(0xFC0, 1, false)]
    public void OutfitAcceptsOnlyTheRepeatedLodAndDefaultDictionaryState(int extensionLod, int dictionaryWord, bool supported)
    {
        var title = new byte[28];
        "20010306105532"u8.CopyTo(title);
        var lod = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lod, extensionLod);
        var state = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(state, dictionaryWord);
        var bytes = Dictionary(2, 1, 4, [0x10], new byte[32],
            textureExtension: [.. Chunk(0x0294AF01, title), .. Chunk(0x110, lod)], dictionaryExtension: Chunk(0x0294AF03, state));
        var token = TestContext.Current.CancellationToken;
        Assert.Throws<InvalidDataException>(() => RwTxdFile.ParseNative(bytes, token));
        var (textures, refusal) = new RwPs2TextureDictionary(bytes, allowOutfitExtensions: true).Decode(token);
        if (supported)
        {
            Assert.Null(refusal);
            Assert.Equal(0xFC0u, Assert.Single(textures).HeaderWord60);
        }
        else
        {
            Assert.Empty(textures);
            Assert.NotNull(refusal);
        }
    }

    /// <summary>Authors an independent exact single-texture dictionary with all register fields present.</summary>
    internal static byte[] Dictionary(int width, int height, int depth, byte[] pixels, byte[] palette,
        ushort version = 0, bool palette32 = false, int? worldMaximumMip = null,
        byte[]? textureExtension = null, byte[]? dictionaryExtension = null)
    {
        var header = new byte[64];
        BinaryPrimitives.WriteInt32LittleEndian(header, width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), height);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), depth);
        var paletteFlag = depth switch { 4 => 0x4000, 8 => 0x2000, _ => 0 };
        var format = (depth == 32 || palette32 ? 0x0504 : 0x0104) | paletteFlag | (worldMaximumMip.HasValue ? 0x9000 : 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)format);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), version);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), Tex0(width, height, depth, palette32));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 0x1C);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), worldMaximumMip is { } mip ? (uint)mip << 2 :
            textureExtension is null ? 0x12345678u : 0u);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32), 0x0123456789ABCDEF);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(40), 0xFEDCBA9876543210);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(48), worldMaximumMip.HasValue ? pixels.Length : (width * height * depth + 7) / 8);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(52), palette.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56), 0x800);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), 0xFC0);
        var raster = Chunk(1, [.. Chunk(1, header), .. Chunk(1, [.. pixels, .. palette])]);
        var texture = Chunk(21, [.. Chunk(1, [0x50, 0x53, 0x32, 0, (byte)(worldMaximumMip.HasValue ? 6 : 2), 0x11, 0, 0]),
            .. Chunk(2, "native.png\0\0"u8.ToArray()), .. Chunk(2, new byte[4]), .. raster, .. Chunk(3, textureExtension ?? [])]);
        return Chunk(22, [.. Chunk(1, [1, 0, 0, 0]), .. texture, .. (dictionaryExtension is null ? Array.Empty<byte>() : Chunk(3, dictionaryExtension))]);
    }

    /// <summary>Authors independent TEX0 dimensions and storage modes; component decoding is not reused.</summary>
    private static ulong Tex0(int width, int height, int depth, bool palette32 = false)
    {
        var psm = depth switch { 4 => 0x14UL, 8 => 0x13UL, 16 => 2UL, _ => 0UL };
        return (psm << 20) | ((ulong)BitOperations.Log2((uint)width) << 26) |
            ((ulong)BitOperations.Log2((uint)height) << 30) | (1UL << 34) |
            (depth is 4 or 8 && !palette32 ? 10UL << 51 : 0);
    }

    /// <summary>Frames the exact authored payload with no inferred padding.</summary>
    private static byte[] Chunk(uint type, byte[] payload)
    {
        var result = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result, type);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), 0x310);
        payload.CopyTo(result, 12);
        return result;
    }
}
