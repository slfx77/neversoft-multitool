using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Psx;

/// <summary>Exercises the actual PSX preview lookup without changing pixels, physical occurrence or source interpretation.</summary>
public sealed class PsxPalettePreviewTests
{
    private const uint NameHash = 0x12345678;
    private const uint FirstTexId = 0x11111111;
    private const uint SecondTexId = 0x22222222;
    private static readonly byte[] Indexed4Payload = [0x10, 0x32, 0, 0];
    private static readonly byte[] Indexed8Payload = [0, 1, 2, 3];
    private static readonly byte[] ZeroIndices = [0, 0, 0, 0];
    private static readonly byte[] DirectPixels = [0, 0xF8, 0, 0xF8, 0, 0xF8, 0, 0xF8];
    private static readonly byte[] ExpectedWordsPrefix = [0x1F, 0x80, 0xE0, 3, 0x84, 0x10, 0x1F, 0xFC, 0x1F, 0x7C, 0x1F, 0x80];
    private static readonly byte[] ExpectedOrdinaryPixels = [255, 0, 0, 255, 0, 255, 0, 255, 32, 32, 32, 255, 0, 0, 0, 0];
    private static readonly byte[] ExpectedRuntimeAlpha = [254, 253, 253, 0];
    private static readonly int[] TransparentIndices = [3, 4];

    /// <summary>Exact CLUT words, duplicate colors and high bits remain distinct from ordinary and native pixel alpha.</summary>
    /// <param name="paletteSize">The actual sixteen- or 256-entry source table.</param>
    [Theory]
    [InlineData(16)]
    [InlineData(256)]
    public void PreviewRetainsExactIndexedPaletteAndUnchangedPixels(int paletteSize)
    {
        var words = CreateWords(paletteSize);
        var payload = paletteSize == 16 ? Indexed4Payload : Indexed8Payload;
        var data = BuildLibrary([new PaletteRecord(FirstTexId, words)],
            [new TextureRecord(FirstTexId, 0, (uint)paletteSize, payload)]);
        var original = data.ToArray();
        var location = new SceneSourceLocation("generation:7/archive", "texture:0");

        var preview = PsxLibraryLookup.ExtractPreviewAt(data, 0, "indexed.psx", location);
        var legacy = PsxLibrary.ExtractTextureAt(data, 0, "indexed.psx");
        var native = PsxLibrary.ExtractTextureAt(data, 0, "indexed.psx", preserveRuntimeSemiTransparency: true);

        Assert.NotNull(preview);
        Assert.NotNull(legacy);
        Assert.NotNull(native);
        var palette = Assert.IsType<ScenePalette>(preview.Value.Palette);
        Assert.Equal((4, 1), (preview.Value.Width, preview.Value.Height));
        Assert.Equal(ExpectedOrdinaryPixels, preview.Value.Rgba);
        Assert.Equal(legacy.Value.Rgba, preview.Value.Rgba);
        Assert.Equal(ExpectedRuntimeAlpha, Enumerable.Range(0, 4).Select(index => native.Value.Rgba[index * 4 + 3]).ToArray());
        Assert.Equal(ScenePaletteEncoding.X555, palette.Encoding);
        Assert.Equal(paletteSize, palette.Entries.Count);
        Assert.Equal(paletteSize * 2, palette.OriginalByteLength);
        Assert.Equal(ExpectedWordsPrefix, palette.OriginalContent[..ExpectedWordsPrefix.Length].ToArray());
        for (var index = 0; index < words.Length; index++)
        {
            Assert.Equal(words[index], BinaryPrimitives.ReadUInt16LittleEndian(palette.OriginalContent[(index * 2)..]));
        }
        Assert.Equal(new ScenePaletteEntry(32, 32, 32, 255), palette.Entries[2]);
        Assert.Equal(new ScenePaletteEntry(255, 0, 255, 255), palette.Entries[3]);
        Assert.Equal(palette.Entries[0], palette.Entries[5]);
        Assert.Equal(palette.Entries[3], palette.Entries[4]);
        Assert.All(palette.Entries, entry => Assert.Equal((byte)255, entry.A));
        Assert.Equal(TransparentIndices, palette.TransparentIndices);
        Assert.Equal("psx.bgr555.floor-scale", palette.ExpansionRule.Id);
        Assert.Equal(SceneValueProvenance.ReverseEngineered, palette.ExpansionRule.Provenance);
        var rule = Assert.IsType<ScenePaletteRule>(palette.TransparencyRule);
        Assert.Equal("psx.preview.magenta-key", rule.Id);
        Assert.Equal(SceneValueProvenance.Assumed, rule.Provenance);
        Assert.Contains("not native STP", rule.Evidence, StringComparison.Ordinal);
        Assert.Equal(original, data);
    }

    /// <summary>Duplicate name hashes, swapped name-table indices and duplicate CLUT IDs cannot replace physical selection or first-match order.</summary>
    [Fact]
    public void PreviewUsesPhysicalRecordAndFirstMatchingClut()
    {
        var red = FilledWords(16, 0x001F);
        var green = FilledWords(16, 0x03E0);
        var blue = FilledWords(16, 0x7C00);
        var data = BuildLibrary(
            [new PaletteRecord(FirstTexId, red), new PaletteRecord(FirstTexId, green), new PaletteRecord(SecondTexId, blue)],
            [new TextureRecord(SecondTexId, 1, 16, ZeroIndices), new TextureRecord(FirstTexId, 0, 16, ZeroIndices)]);
        var entries = PsxLibrary.EnumerateTextures(data);
        Assert.All(entries, entry => Assert.Equal(NameHash, entry.NameHash));

        var first = PsxLibraryLookup.ExtractPreviewAt(data, 0, "duplicate.psx", new SceneSourceLocation("original", "texture:0"));
        var second = PsxLibraryLookup.ExtractPreviewAt(data, 1, "duplicate.psx", new SceneSourceLocation("original", "texture:1"));

        Assert.NotNull(first);
        Assert.NotNull(second);
        var firstPalette = Assert.IsType<ScenePalette>(first.Value.Palette);
        var secondPalette = Assert.IsType<ScenePalette>(second.Value.Palette);
        Assert.Equal((ushort)0x7C00, BinaryPrimitives.ReadUInt16LittleEndian(firstPalette.OriginalContent));
        Assert.Equal((ushort)0x001F, BinaryPrimitives.ReadUInt16LittleEndian(secondPalette.OriginalContent));
        Assert.Equal(new ScenePaletteEntry(0, 0, 255, 255), firstPalette.Entries[0]);
        Assert.Equal(new ScenePaletteEntry(255, 0, 0, 255), secondPalette.Entries[0]);
        Assert.Equal((byte)255, first.Value.Rgba[2]);
        Assert.Equal((byte)255, second.Value.Rgba[0]);
        Assert.Empty(firstPalette.TransparentIndices);
        Assert.Empty(secondPalette.TransparentIndices);
    }

    /// <summary>The palette owns only its bounded snapshot and retains exact nested source provenance after original bytes are released.</summary>
    [Fact]
    public void PreviewRetainsIndependentPaletteAndOriginalOccurrence()
    {
        var words = CreateWords(16);
        var data = BuildLibrary([new PaletteRecord(FirstTexId, words)],
            [new TextureRecord(FirstTexId, 0, 16, Indexed4Payload)]);
        var reference = new AssetReference("catalog:7", "nested/library.psx", "archive-occurrence:second");
        var location = new SceneSourceLocation("generation:7/catalog:7", "texture:0", assetReference: reference);
        var preview = PsxLibraryLookup.ExtractPreviewAt(data, 0, "duplicate.psx", location);

        Assert.NotNull(preview);
        var palette = Assert.IsType<ScenePalette>(preview.Value.Palette);
        var hash = palette.OriginalSha256;
        var copied = palette.CopyOriginalContent();
        copied[0] = 0;
        Array.Clear(data);
        Array.Clear(words);

        var retainedLocation = Assert.IsType<SceneSourceLocation>(palette.Location);
        Assert.Same(location, retainedLocation);
        Assert.Same(reference, retainedLocation.AssetReference);
        Assert.Equal(location.SourceIdentity, palette.Container);
        Assert.Equal("texture:0", retainedLocation.ElementIdentity);
        Assert.Null(retainedLocation.ByteOffset);
        Assert.Null(retainedLocation.ByteLength);
        Assert.Equal((ushort)0x801F, BinaryPrimitives.ReadUInt16LittleEndian(palette.OriginalContent));
        Assert.Equal(hash, palette.OriginalSha256);
        Assert.Equal(ExpectedOrdinaryPixels, preview.Value.Rgba);
    }

    /// <summary>Metadata cannot make an undecodable missing-CLUT or truncated record into an admitted preview.</summary>
    /// <param name="missingPalette">Whether the recognized record has no matching CLUT instead of an incomplete payload.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingPaletteOrTruncatedPixelsPreservesNull(bool missingPalette)
    {
        var words = CreateWords(16);
        var paletteId = missingPalette ? SecondTexId : FirstTexId;
        var data = BuildLibrary([new PaletteRecord(paletteId, words)],
            [new TextureRecord(FirstTexId, 0, 16, Indexed4Payload)]);
        if (!missingPalette)
        {
            data = data[..^1]; // One missing alignment byte is neither a complete gap nor the allowed absent final gap.
        }
        var legacyDiagnostics = new List<string>();
        var previewDiagnostics = new List<string>();

        Assert.Null(PsxLibrary.ExtractTextureAt(data, 0, "invalid.psx", legacyDiagnostics));
        Assert.Null(PsxLibraryLookup.ExtractPreviewAt(data, 0, "invalid.psx", new SceneSourceLocation("original"), previewDiagnostics));
        Assert.Equal(legacyDiagnostics, previewDiagnostics);
        Assert.NotEmpty(previewDiagnostics);
    }

    /// <summary>A valid direct-color PowerVR record retains its original pixels and exposes no invented CLUT.</summary>
    [Fact]
    public void DirectColorPreviewRemainsUnpaletted()
    {
        var data = BuildLibrary([], [new TextureRecord(FirstTexId, 0, 65536, DirectPixels, 2, 2)]);
        var preview = PsxLibraryLookup.ExtractPreviewAt(data, 0, "direct.psx", new SceneSourceLocation("original"));
        var legacy = PsxLibrary.ExtractTextureAt(data, 0, "direct.psx");

        Assert.NotNull(preview);
        Assert.NotNull(legacy);
        Assert.Null(preview.Value.Palette);
        Assert.Equal((2, 2), (preview.Value.Width, preview.Value.Height));
        Assert.Equal(legacy.Value.Rgba, preview.Value.Rgba);
        Assert.Equal((byte)255, preview.Value.Rgba[0]);
    }

    /// <summary>The existing final-record exception for a completely absent alignment gap still admits the same pixels and CLUT.</summary>
    [Fact]
    public void MissingCompleteFinalAlignmentPreservesAdmission()
    {
        var data = BuildLibrary([new PaletteRecord(FirstTexId, CreateWords(16))],
            [new TextureRecord(FirstTexId, 0, 16, Indexed4Payload)])[..^2];
        var preview = PsxLibraryLookup.ExtractPreviewAt(data, 0, "final.psx", new SceneSourceLocation("original"));
        var legacy = PsxLibrary.ExtractTextureAt(data, 0, "final.psx");

        Assert.NotNull(preview);
        Assert.NotNull(legacy);
        Assert.IsType<ScenePalette>(preview.Value.Palette);
        Assert.Equal(ExpectedOrdinaryPixels, preview.Value.Rgba);
        Assert.Equal(legacy.Value.Rgba, preview.Value.Rgba);
    }

    /// <summary>Original ordinal and magic rejection retain their exact diagnostics through the preview entry point.</summary>
    /// <param name="ordinal">The requested physical record.</param>
    /// <param name="invalidMagic">Whether the original library header is invalid.</param>
    [Theory]
    [InlineData(-1, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public void InvalidOrdinalOrMagicPreservesRejection(int ordinal, bool invalidMagic)
    {
        var data = BuildLibrary([new PaletteRecord(FirstTexId, CreateWords(16))],
            [new TextureRecord(FirstTexId, 0, 16, Indexed4Payload)]);
        if (invalidMagic)
        {
            data[0] = 0xFF;
        }
        var legacyDiagnostics = new List<string>();
        var previewDiagnostics = new List<string>();

        Assert.Null(PsxLibrary.ExtractTextureAt(data, ordinal, "rejected.psx", legacyDiagnostics));
        Assert.Null(PsxLibraryLookup.ExtractPreviewAt(data, ordinal, "rejected.psx", new SceneSourceLocation("original"), previewDiagnostics));
        Assert.Equal(legacyDiagnostics, previewDiagnostics);
        Assert.NotEmpty(previewDiagnostics);
    }

    private static ushort[] CreateWords(int count)
    {
        var words = new ushort[count];
        words[0] = 0x801F;
        words[1] = 0x03E0;
        words[2] = 0x1084; // 4 * 255 / 31 = 32, unlike bit replication (33).
        words[3] = 0xFC1F;
        words[4] = 0x7C1F;
        words[5] = 0x801F;
        return words;
    }

    private static ushort[] FilledWords(int count, ushort value)
    {
        var words = new ushort[count];
        Array.Fill(words, value);
        return words;
    }

    private static byte[] BuildLibrary(PaletteRecord[] palettes, TextureRecord[] textures)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x00020004u);
        writer.Write(16u); // tagged-chunk list offset
        writer.Write(0u); // object count
        writer.Write(0u); // mesh count
        writer.Write(uint.MaxValue); // end of tagged chunks
        writer.Write((uint)textures.Length);
        for (var index = 0; index < textures.Length; index++)
        {
            writer.Write(NameHash);
        }
        WritePalettes(writer, palettes, 16);
        WritePalettes(writer, palettes, 256);
        writer.Write((uint)textures.Length);
        var pointerOffset = stream.Position;
        for (var index = 0; index < textures.Length; index++)
        {
            writer.Write(0u);
        }
        for (var index = 0; index < textures.Length; index++)
        {
            var texture = textures[index];
            var recordOffset = stream.Position;
            stream.Position = pointerOffset + index * 4;
            writer.Write((uint)recordOffset);
            stream.Position = recordOffset;
            writer.Write(0u); // flags
            writer.Write(texture.PaletteSize);
            writer.Write(texture.TexId);
            writer.Write(texture.NameIndex);
            writer.Write((ushort)texture.Width);
            writer.Write((ushort)texture.Height);
            if (texture.PaletteSize == 65536)
            {
                writer.Write(0x901u); // RGB565 rectangle, no CLUT
                writer.Write((uint)texture.Payload.Length);
            }
            writer.Write(texture.Payload);
        }
        return stream.ToArray();
    }

    private static void WritePalettes(BinaryWriter writer, PaletteRecord[] palettes, int size)
    {
        writer.Write((uint)palettes.Count(palette => palette.Words.Length == size));
        foreach (var palette in palettes)
        {
            if (palette.Words.Length != size)
            {
                continue;
            }
            writer.Write(palette.TexId);
            foreach (var word in palette.Words)
            {
                writer.Write(word);
            }
        }
    }

    private sealed record PaletteRecord(uint TexId, ushort[] Words);
    private sealed record TextureRecord(uint TexId, uint NameIndex, uint PaletteSize, byte[] Payload, int Width = 4, int Height = 1);
}
