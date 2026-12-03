using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Nds;

/// <summary>Verifies source palette presentation without changing the DS decoder's pixel or transparency rules.</summary>
public sealed class NdsTexturePaletteTests
{
    /// <summary>The expected authored color-zero hole for indexed formats.</summary>
    private static readonly int[] AuthoredTransparentIndices = [0];

    /// <summary>The expected authored zero and inferred duplicate holes within the existing index limit.</summary>
    private static readonly int[] InferredTransparentIndices = [0, 1, 31];

    /// <summary>Exact ordered words, duplicate colors, the unused high bit and original source occurrence survive independent snapshots.</summary>
    [Fact]
    public void DescribePalette_PreservesSourceWordsColorsAndIndependentSnapshots()
    {
        ushort[] words = [0x801F, 0x03E0, 0x0421, 0x801F];
        var entry = CreateEntry(NdsTextureFormat.Palette256, words);
        var reference = new AssetReference("catalog:7", "nested/bank.texture", "archive-occurrence:second");
        var location = new SceneSourceLocation(" generation:7/catalog:7 ", " palette:3 ", 17, 8, reference);
        var palette = Assert.IsType<ScenePalette>(NdsTextureDecoder.DescribePalette(entry, location));

        Assert.Equal(ScenePaletteEncoding.X555, palette.Encoding);
        Assert.Same(location, palette.Location);
        Assert.Equal(location.SourceIdentity, palette.Container);
        Assert.Same(reference, Assert.IsType<SceneSourceLocation>(palette.Location).AssetReference);
        Assert.Equal(new byte[] { 0x1F, 0x80, 0xE0, 0x03, 0x21, 0x04, 0x1F, 0x80 },
            palette.CopyOriginalContent());
        ScenePaletteEntry[] expected =
        [
            new(255, 0, 0, 255), new(0, 255, 0, 255),
            new(8, 8, 8, 255), new(255, 0, 0, 255)
        ];
        Assert.Equal(expected, palette.Entries);
        Assert.Empty(palette.TransparentIndices);
        Assert.Equal("nds.bgr555.expand5-to8", palette.ExpansionRule.Id);
        Assert.Equal(SceneValueProvenance.ReverseEngineered, palette.ExpansionRule.Provenance);

        var texels = new byte[entry.PixelBytes];
        texels[0] = 0;
        texels[1] = 1;
        texels[2] = 2;
        texels[3] = 3;
        var decoded = NdsTextureDecoder.Decode(entry, texels);
        for (var index = 0; index < expected.Length; index++)
        {
            Assert.Equal(new[] { expected[index].R, expected[index].G, expected[index].B, expected[index].A },
                decoded.AsSpan(7 * 8 * 4 + index * 4, 4).ToArray());
        }

        var parameters = Assert.Single(palette.AuxiliaryTables);
        Assert.Equal("TEXIMAGE_PARAM", parameters.Name);
        Assert.Equal("u32-le", parameters.Encoding);
        Assert.Equal(entry.TexImageParam, BinaryPrimitives.ReadUInt32LittleEndian(parameters.Content));
        Assert.Equal(location.SourceIdentity, parameters.Container);
        Assert.NotNull(parameters.Location);
        Assert.Equal(location.ElementIdentity, parameters.Location.ElementIdentity);
        Assert.Same(reference, parameters.Location.AssetReference);
        Assert.Null(parameters.Location.ByteOffset);
        Assert.Null(parameters.Location.ByteLength);
        Assert.Equal(SceneValueProvenance.Authored,
            Assert.IsType<ScenePaletteRule>(parameters.Interpretation).Provenance);
        var originalHash = palette.OriginalSha256;
        var tableHash = parameters.Sha256;
        words[0] = 0;
        var copiedPalette = palette.CopyOriginalContent();
        copiedPalette[0] = 0;
        var copiedTable = parameters.CopyContent();
        copiedTable[0] = 0;
        Assert.Equal((byte)0x1F, palette.OriginalContent[0]);
        Assert.Equal(entry.TexImageParam, BinaryPrimitives.ReadUInt32LittleEndian(parameters.Content));
        Assert.Equal(expected, palette.Entries);
        Assert.Equal(originalHash, palette.OriginalSha256);
        Assert.Equal(tableHash, parameters.Sha256);
    }

    /// <summary>All indexed formats keep authored color-zero holes separate from opaque expanded colors.</summary>
    /// <param name="format">The existing indexed decoder branch.</param>
    /// <param name="color0Transparent">The authored color-zero setting.</param>
    [Theory]
    [InlineData(NdsTextureFormat.Palette4, false)]
    [InlineData(NdsTextureFormat.Palette4, true)]
    [InlineData(NdsTextureFormat.Palette16, false)]
    [InlineData(NdsTextureFormat.Palette16, true)]
    [InlineData(NdsTextureFormat.Palette256, false)]
    [InlineData(NdsTextureFormat.Palette256, true)]
    public void DescribePalette_IndexedColorZeroRemainsAuthored(NdsTextureFormat format, bool color0Transparent)
    {
        var entry = CreateEntry(format, [0x001F, 0x03E0], color0Transparent);
        var palette = Assert.IsType<ScenePalette>(
            NdsTextureDecoder.DescribePalette(entry, new SceneSourceLocation("bank:1", "palette:0")));

        Assert.Equal(color0Transparent ? AuthoredTransparentIndices : [], palette.TransparentIndices);
        var rule = Assert.IsType<ScenePaletteRule>(palette.TransparencyRule);
        Assert.Equal(SceneValueProvenance.Authored, rule.Provenance);
        Assert.Equal("nds.indexed.color0", rule.Id);
        Assert.All(palette.Entries, color => Assert.Equal((byte)255, color.A));
        var decoded = NdsTextureDecoder.Decode(entry, new byte[entry.PixelBytes]);
        Assert.Equal(color0Transparent ? (byte)0 : (byte)255, decoded[7 * 8 * 4 + 3]);
        var parameters = Assert.Single(palette.AuxiliaryTables);
        Assert.Equal(color0Transparent,
            (BinaryPrimitives.ReadUInt32LittleEndian(parameters.Content) & (1u << 29)) != 0);
    }

    /// <summary>The existing near-magenta assumption applies only through index 31 and never rewrites palette alpha or original words.</summary>
    [Fact]
    public void DescribePalette_InferredDuplicateHolesPreserveTheExistingThirtyTwoIndexLimit()
    {
        var words = new ushort[33];
        Array.Fill(words, (ushort)0x03E0);
        words[0] = 0xFC1F;
        words[1] = 0x7C1F;
        words[2] = 0x7C1B;
        words[31] = 0x7C1C;
        words[32] = 0x7C1F;
        var entry = CreateEntry(NdsTextureFormat.Palette256, words, true);
        var palette = Assert.IsType<ScenePalette>(
            NdsTextureDecoder.DescribePalette(entry, new SceneSourceLocation("bank:1", "palette:0")));

        Assert.Equal(InferredTransparentIndices, palette.TransparentIndices);
        var rule = Assert.IsType<ScenePaletteRule>(palette.TransparencyRule);
        Assert.Equal(SceneValueProvenance.Assumed, rule.Provenance);
        Assert.Equal("nds.indexed.color0-and-inferred-magenta-duplicates", rule.Id);
        Assert.NotNull(rule.Evidence);
        Assert.Contains("authors index 0", rule.Evidence, StringComparison.Ordinal);
        Assert.Contains("Additional holes are assumed", rule.Evidence, StringComparison.Ordinal);
        Assert.All(palette.Entries, color => Assert.Equal((byte)255, color.A));
        Assert.Equal((ushort)0xFC1F, BinaryPrimitives.ReadUInt16LittleEndian(palette.OriginalContent));
        var texels = new byte[entry.PixelBytes];
        texels[0] = 0;
        texels[1] = 1;
        texels[2] = 31;
        texels[3] = 32;
        var decoded = NdsTextureDecoder.Decode(entry, texels);
        Assert.Equal(new byte[] { 0, 0, 0, 255 },
            Enumerable.Range(0, 4).Select(index => decoded[7 * 8 * 4 + index * 4 + 3]).ToArray());
        var gx = NdsTextureDecoder.DecodeGx(entry, texels);
        Assert.Equal(new byte[] { 0, 255, 255, 255 },
            Enumerable.Range(0, 4).Select(index => gx[7 * 8 * 4 + index * 4 + 3]).ToArray());
    }

    /// <summary>Alpha-indexed formats retain authored per-texel alpha and ignore color-zero holes exactly as the existing decoder does.</summary>
    /// <param name="format">The existing alpha-indexed decoder branch.</param>
    /// <param name="color0Transparent">A retained flag that does not affect this format's palette-wide transparency.</param>
    [Theory]
    [InlineData(NdsTextureFormat.A3I5, false)]
    [InlineData(NdsTextureFormat.A3I5, true)]
    [InlineData(NdsTextureFormat.A5I3, false)]
    [InlineData(NdsTextureFormat.A5I3, true)]
    public void DescribePalette_PerTexelAlphaDoesNotInventPaletteHoles(NdsTextureFormat format, bool color0Transparent)
    {
        var entry = CreateEntry(format, [0x7C1F, 0x7C1F], color0Transparent);
        var palette = Assert.IsType<ScenePalette>(
            NdsTextureDecoder.DescribePalette(entry, new SceneSourceLocation("bank:1", "palette:0")));

        Assert.Empty(palette.TransparentIndices);
        Assert.All(palette.Entries, color => Assert.Equal((byte)255, color.A));
        var rule = Assert.IsType<ScenePaletteRule>(palette.TransparencyRule);
        Assert.Equal(SceneValueProvenance.Authored, rule.Provenance);
        Assert.Equal(format == NdsTextureFormat.A3I5 ? "nds.a3i5.per-texel-alpha" : "nds.a5i3.per-texel-alpha", rule.Id);
        var texels = new byte[entry.PixelBytes];
        texels[1] = format == NdsTextureFormat.A3I5 ? (byte)0xE1 : (byte)0xF9;
        texels[2] = format == NdsTextureFormat.A3I5 ? (byte)0x60 : (byte)0x78;
        var decoded = NdsTextureDecoder.Decode(entry, texels);
        var partialAlpha = format == NdsTextureFormat.A3I5 ? (byte)(3 * 255 / 7) : (byte)(15 * 255 / 31);
        Assert.Equal(new[] { (byte)0, (byte)255, partialAlpha },
            Enumerable.Range(0, 3).Select(index => decoded[7 * 8 * 4 + index * 4 + 3]).ToArray());
    }

    /// <summary>Direct and unsupported formats expose no palette even when their record happens to retain palette words.</summary>
    /// <param name="format">A branch without supported indexed palette presentation.</param>
    [Theory]
    [InlineData(NdsTextureFormat.None)]
    [InlineData(NdsTextureFormat.Direct16)]
    [InlineData(NdsTextureFormat.Compressed4X4)]
    public void DescribePalette_DirectOrUnsupportedFormatReturnsNull(NdsTextureFormat format)
    {
        Assert.Null(NdsTextureDecoder.DescribePalette(CreateEntry(format, [0x7C1F]),
            new SceneSourceLocation("bank:1")));
    }

    /// <summary>Absent palette data remains absent for every supported indexed format.</summary>
    /// <param name="format">The existing indexed decoder branch.</param>
    [Theory]
    [InlineData(NdsTextureFormat.Palette4)]
    [InlineData(NdsTextureFormat.Palette16)]
    [InlineData(NdsTextureFormat.Palette256)]
    [InlineData(NdsTextureFormat.A3I5)]
    [InlineData(NdsTextureFormat.A5I3)]
    public void DescribePalette_EmptyPaletteReturnsNull(NdsTextureFormat format)
    {
        Assert.Null(NdsTextureDecoder.DescribePalette(CreateEntry(format, []), new SceneSourceLocation("bank:1")));
    }

    /// <summary>The inclusive bank limit bounds raw, expanded and auxiliary content before copying an oversized palette.</summary>
    [Fact]
    public void DescribePalette_EnforcesTheExistingBankEntryBudget()
    {
        var location = new SceneSourceLocation("bank:1");
        var palette = Assert.IsType<ScenePalette>(
            NdsTextureDecoder.DescribePalette(CreateEntry(NdsTextureFormat.Palette256, new ushort[256]), location));

        Assert.Equal(256, palette.Entries.Count);
        Assert.Equal(512, palette.OriginalByteLength);
        Assert.Equal(4, Assert.Single(palette.AuxiliaryTables).ByteLength);
        Assert.Empty(palette.TransparentIndices);
        var failure = Assert.Throws<ArgumentOutOfRangeException>(() =>
            NdsTextureDecoder.DescribePalette(CreateEntry(NdsTextureFormat.Palette256, new ushort[257]), location));
        Assert.Equal("entry", failure.ParamName);
    }

    /// <summary>A declared byte extent must describe the retained palette bytes rather than another record.</summary>
    [Fact]
    public void DescribePalette_RejectsConflictingSourceExtent()
    {
        Assert.Throws<ArgumentException>(() => NdsTextureDecoder.DescribePalette(
            CreateEntry(NdsTextureFormat.Palette16, [0, 1]), new SceneSourceLocation("bank:1", "palette:0", 17, 3)));
    }

    /// <summary>Required reader inputs fail explicitly instead of creating a palette with invented source identity.</summary>
    [Fact]
    public void DescribePalette_RejectsNullReaderInputs()
    {
        var entry = CreateEntry(NdsTextureFormat.Palette16, [0, 1]);
        Assert.Throws<ArgumentNullException>(() => NdsTextureDecoder.DescribePalette(null!, new SceneSourceLocation("bank:1")));
        Assert.Throws<ArgumentNullException>(() => NdsTextureDecoder.DescribePalette(entry, null!));
    }

    /// <summary>Creates one legal minimum-size GX texture record with independent source words and matching format/flag bits.</summary>
    /// <param name="format">The original GX format.</param>
    /// <param name="words">The mutable reader-owned palette.</param>
    /// <param name="color0Transparent">Whether the original parameter word sets bit 29.</param>
    /// <returns>An 8 by 8 texture record retaining arbitrary authored address/repeat bits.</returns>
    private static NdsTextureEntry CreateEntry(NdsTextureFormat format, ushort[] words, bool color0Transparent = false)
    {
        var bits = format switch
        {
            NdsTextureFormat.Palette4 => 2,
            NdsTextureFormat.Palette16 or NdsTextureFormat.Compressed4X4 => 4,
            NdsTextureFormat.Direct16 => 16,
            _ => 8
        };
        var parameters = ((uint)format << 26) | (color0Transparent ? 1u << 29 : 0) | 0x00012345u;
        return new NdsTextureEntry(0xDEADBEEF, 8 * 8 * bits / 8, parameters, format, 8, 8, color0Transparent, words);
    }
}
