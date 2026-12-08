using JetBrains.Annotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Font;

/// <summary>Writes deterministic inspection JSON for Neversoft bitmap fonts.</summary>
public static partial class FntJsonExporter
{
    public const string SchemaName = "neversoft.bitmapFont";
    public const int CurrentSchemaVersion = 1;

    private const string CharacterMapNoteText =
        "Font::CharMap is runtime state assigned by game code; no .fnt records which ordering " +
        "its author used, and the orderings are not stable across builds (the THPS2 prototype's " +
        "s2bio.fnt maps glyph 48 to 'a', retail THPS2's puts '_' there and shifts lowercase to " +
        "49). A candidate mapping every glyph is therefore not evidence it is the right one.";


    public static string Serialize(
        string sourceFile,
        FntFile font,
        FntAtlas atlas,
        string atlasFileName,
        FntCharacterMap.Mode? characterMapMode = null)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(atlas);

        var indexed = font.IndexedAtlas;
        if (indexed is not null && characterMapMode is not null)
        {
            throw new ArgumentException("The font stores its own character codes. --charmap applies to legacy fonts.",
                nameof(characterMapMode));
        }

        var characters = characterMapMode is { } mode
            ? FntCharacterMap.Characters(mode, font.Glyphs.Length)
            : null;

        var manifest = new Manifest
        {
            Schema = SchemaName,
            SchemaVersion = CurrentSchemaVersion,
            Source = Path.GetFileName(sourceFile),
            ByteOrder = "littleEndian",
            SerializedSize = font.SerializedSize,
            SerializedSha256 = font.SerializedSha256,
            Layout = font.Layout switch
            {
                FntLayout.PalettedWithAdvance => "palettedWithAdvance",
                FntLayout.CompactWithoutPalette => "compactWithoutPalette",
                FntLayout.Ps2IndexedAtlas => "ps2IndexedAtlasV1",
                FntLayout.PspIndexedAtlas => "pspIndexedAtlasV1",
                _ => throw new InvalidDataException($"Unsupported font layout {font.Layout}")
            },
            PixelFormat = indexed is not null ? "clut8" : font.HasPalette ? "clut4" : "unpaletted4",
            PixelNibbleOrder = indexed is not null ? null : font.HasPalette ? "lowNibbleFirst" : "highNibbleFirst",
            // How the exporter chose to render the values, not a claim about what they mean:
            // with no CLUT in the file and no decompiled Dreamcast loader, coverage and
            // palette-index readings are indistinguishable from the bytes.
            PixelInterpretation = font.HasPalette ? "paletteIndex" : "coverageAlphaOnWhite",
            GlyphCount = font.Glyphs.Length,
            CharacterMapStatus = indexed is not null ? "storedCodes"
                : characterMapMode is null ? "notApplied" : "appliedFromCallerArgument",
            CharacterMapMode = characterMapMode is { } applied ? (int)applied : null,
            CharacterMapNote = indexed is null ? CharacterMapNoteText : null,
            CharacterMapCandidates = indexed is not null ? [] : Enum.GetValues<FntCharacterMap.Mode>()
                .Select(candidate => new ManifestCharacterMapCandidate
                {
                    Mode = (int)candidate,
                    Name = CandidateName(candidate),
                    MapsEveryGlyph = FntCharacterMap.MapsEveryGlyph(candidate, font.Glyphs.Length),
                    GlyphCountMatchesFullSet =
                        font.Glyphs.Length == FntCharacterMap.HighestMappedIndex(candidate) + 1,
                    UnmappedGlyphCount = Math.Max(
                        0,
                        font.Glyphs.Length - (FntCharacterMap.HighestMappedIndex(candidate) + 1))
                })
                .ToArray(),
            Atlas = new ManifestAtlas
            {
                File = atlasFileName,
                Width = atlas.Width,
                Height = atlas.Height,
                Padding = atlas.Padding
            },
            SourceAtlas = indexed is null ? null : new ManifestSourceAtlas
            {
                Width = indexed.Width,
                Height = indexed.Height,
                DefaultHeight = indexed.DefaultHeight,
                DefaultBaseline = indexed.DefaultBaseline
            },
            Palette = font.HasPalette
                ? Enumerable.Range(0, font.PaletteColorCount)
                    .Select(index => ToManifestPaletteEntry(font, index))
                    .ToArray()
                : null,
            FallbackGlyph = ToManifestFallbackGlyph(font),
            Glyphs = font.Glyphs
                .Select(glyph => ToManifestGlyph(glyph, atlas.Cells[glyph.Index], characters))
                .ToArray()
        };

        return JsonSerializer.Serialize(manifest, BitmapFontManifestJsonContext.Default.Manifest);
    }

    private static string CandidateName(FntCharacterMap.Mode mode)
    {
        return mode switch
        {
            FntCharacterMap.Mode.Standard => "standard",
            FntCharacterMap.Mode.Numeric => "numeric",
            FntCharacterMap.Mode.LowercaseFirst => "lowercaseFirst",
            _ => throw new InvalidDataException($"Unsupported character map mode {mode}")
        };
    }

    /// <summary>
    ///     Reports each CLUT entry through the same conversion the atlas uses, so the manifest
    ///     and the PNG can never disagree about a colour.
    /// </summary>
    private static ManifestPaletteEntry ToManifestPaletteEntry(FntFile font, int index)
    {
        Span<byte> rgba = stackalloc byte[4];
        FntAtlasBuilder.ToRgba(font, (byte)index, rgba);
        if (font.IndexedAtlas is { } indexed)
        {
            return new ManifestPaletteEntry
            {
                Index = index,
                Raw = "0x" + Convert.ToHexString(indexed.Palette.AsSpan(index * 4, 4)),
                Red = rgba[0],
                Green = rgba[1],
                Blue = rgba[2],
                Alpha = rgba[3],
                SemiTransparentFlag = null
            };
        }

        var entry = font.Palette[index];
        return new ManifestPaletteEntry
        {
            Index = index,
            Raw = $"0x{entry:X4}",
            Red = rgba[0],
            Green = rgba[1],
            Blue = rgba[2],
            Alpha = rgba[3],
            SemiTransparentFlag = (entry & 0x8000) != 0
        };
    }

    /// <summary>
    ///     The unmapped-character box the loader synthesizes at index <c>glyphCount</c>: it
    ///     borrows glyph 0's metrics and fills a same-sized bitmap with the byte <c>0x12</c>
    ///     (<c>FONTTOOLS.cpp:295-329</c>). It is derived, never stored, so it is reported here
    ///     and deliberately kept out of the atlas, which holds authored art only.
    /// </summary>
    private static ManifestFallbackGlyph? ToManifestFallbackGlyph(FntFile font)
    {
        // The prototype loader only reads the paletted layout, so it says nothing about how a
        // palette-less font would build its fallback. Claim nothing there.
        if (font.Layout != FntLayout.PalettedWithAdvance)
        {
            return null;
        }

        var first = font.Glyphs[0];
        return new ManifestFallbackGlyph
        {
            Index = font.Glyphs.Length,
            Width = first.Width,
            Height = first.Height,
            Baseline = first.Baseline,
            AdvanceWidth = first.AdvanceWidth,
            FillByte = "0x12",
            Derivation = "synthesizedByLoaderFromGlyph0; not stored in the file"
        };
    }

    private static ManifestGlyph ToManifestGlyph(FntGlyph glyph, FntAtlasCell cell, string?[]? characters)
    {
        return new ManifestGlyph
        {
            Index = glyph.Index,
            Character = characters?[glyph.Index],
            Width = glyph.Width,
            Height = glyph.Height,
            Baseline = glyph.Baseline,
            AdvanceWidth = glyph.AdvanceWidth,
            WidthUnits = glyph.WidthUnits,
            PixelDataOffset = glyph.PixelDataOffset,
            PixelDataLength = glyph.PixelDataLength,
            AtlasX = cell.X,
            AtlasY = cell.Y,
            SourceCode = glyph.SourceCode,
            SourceX = glyph.SourceX,
            SourceY = glyph.SourceY
        };
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class Manifest
    {
        public required string Schema { get; init; }
        public required int SchemaVersion { get; init; }
        public required string Source { get; init; }
        public required string ByteOrder { get; init; }
        public required int SerializedSize { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public required string? SerializedSha256 { get; init; }
        public required string Layout { get; init; }
        public required string PixelFormat { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public required string? PixelNibbleOrder { get; init; }
        public required string PixelInterpretation { get; init; }
        public required int GlyphCount { get; init; }
        public required string CharacterMapStatus { get; init; }
        public required int? CharacterMapMode { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public required string? CharacterMapNote { get; init; }
        public required ManifestCharacterMapCandidate[] CharacterMapCandidates { get; init; }
        public required ManifestAtlas Atlas { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ManifestSourceAtlas? SourceAtlas { get; init; }
        public required ManifestPaletteEntry[]? Palette { get; init; }
        public required ManifestFallbackGlyph? FallbackGlyph { get; init; }
        public required ManifestGlyph[] Glyphs { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class ManifestCharacterMapCandidate
    {
        public required int Mode { get; init; }
        public required string Name { get; init; }
        public required bool MapsEveryGlyph { get; init; }
        public required bool GlyphCountMatchesFullSet { get; init; }
        public required int UnmappedGlyphCount { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class ManifestAtlas
    {
        public required string File { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required int Padding { get; init; }
    }

    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class ManifestSourceAtlas
    {
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required int DefaultHeight { get; init; }
        public required int DefaultBaseline { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class ManifestPaletteEntry
    {
        public required int Index { get; init; }
        public required string Raw { get; init; }
        public required int Red { get; init; }
        public required int Green { get; init; }
        public required int Blue { get; init; }
        public required int Alpha { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public required bool? SemiTransparentFlag { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class ManifestFallbackGlyph
    {
        public required int Index { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required int Baseline { get; init; }
        public required int? AdvanceWidth { get; init; }
        public required string FillByte { get; init; }
        public required string Derivation { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class ManifestGlyph
    {
        public required int Index { get; init; }
        public required string? Character { get; init; }
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required int Baseline { get; init; }
        public required int? AdvanceWidth { get; init; }
        public required int WidthUnits { get; init; }
        public required int PixelDataOffset { get; init; }
        public required int PixelDataLength { get; init; }
        public required int AtlasX { get; init; }
        public required int AtlasY { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? SourceCode { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? SourceX { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? SourceY { get; init; }
    }
    /// <summary>Roots the complete exported JSON shape without reflection during trimmed CLI publication.</summary>
    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        WriteIndented = true,
        GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(Manifest))]
    private sealed partial class BitmapFontManifestJsonContext : JsonSerializerContext;

}
