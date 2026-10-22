using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the THPS3 rider's texture page, rebuilt from the ROM the way the
///     engine composites it: layout table, prefix-summed palette base, and the two
///     storage forms a part uses.
/// </summary>
public sealed class GbaRiderTexturePageTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)";
    private const string Rom = "Tony Hawk's Pro Skater 3 (USA, Europe).gba";

    private const int RomBase = 0x08000000;
    private const int BodyPaletteOffset = 0x170000;
    private const int BodyArtOffset = 0x170040;
    private const int DeckPaletteOffset = 0x170200;
    private const int DeckArtOffset = 0x170238;

    /// <summary>The first offline deck is real indexed art, including the two colours lost by the old padding heuristic.</summary>
    [Fact]
    public void TheStatedDeckPaletteComposesWithoutChangingBodyOrTransparentHoles()
    {
        var rom = CreateCompositionFixture();
        var body = GbaRiderTexturePage.TryBuild(rom, GbaRiderTexturePage.FirstPartList);
        var page = GbaRiderTexturePage.TryBuildRider(rom);

        Assert.NotNull(body);
        Assert.NotNull(page);
        Assert.Equal(2, page.Value.Parts.Count);
        var deck = page.Value.Parts.Single(part => part.PartId == 10);
        Assert.Equal((43, 0, 21, 42, 208), (deck.X, deck.Y, deck.Width, deck.Height, deck.PaletteBase));
        Assert.Equal(28, deck.Colours.Count);
        Assert.Equal((ushort)0x021A, deck.Colours[26]);
        Assert.Equal((ushort)0x021B, deck.Colours[27]);
        Assert.Equal((ushort)0x021A, page.Value.Palette[234]);
        Assert.Equal((ushort)0x021B, page.Value.Palette[235]);
        Assert.Equal(24, body.Value.Parts[0].Colours.Count);

        var rgba = page.Value.ToRgba();
        var bodyRgba = body.Value.ToRgba();
        for (var y = 0; y < 64; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                var offset = y * 64 + x;
                if (x >= 43 && y < 42)
                {
                    var local = ((y * 21 + x - 43) % 3) switch { 0 => 0, 1 => 26, _ => 27 };
                    Assert.Equal((byte)(208 + local), page.Value.Indices[offset]);
                    Assert.Equal(255, rgba[offset * 4 + 3]);
                }
                else
                {
                    Assert.Equal(body.Value.Indices[offset], page.Value.Indices[offset]);
                    Assert.Equal(bodyRgba.AsSpan(offset * 4, 4).ToArray(), rgba.AsSpan(offset * 4, 4).ToArray());
                }
            }
        }
        Assert.Equal(0, rgba[(42 * 64) * 4 + 3]);
    }

    /// <summary>Forward shared-palette references use later declared uploads without admitting unknown entries or byte wrap.</summary>
    /// <param name="partId">The first part, selecting a literal palette base of 188 or 244.</param>
    /// <param name="localIndex">Its independently authored local texel value.</param>
    /// <param name="includeOwner">Whether a later part uploads the referenced or wrapped shared palette window.</param>
    /// <param name="valid">Whether the original unwrapped index has a declared upload.</param>
    [Theory]
    [InlineData(1, 8, true, true)]
    [InlineData(1, 8, false, false)]
    [InlineData(8, 140, true, false)]
    public void SharedPaletteReferencesRequireDeclaredUploadsWithoutWrapping(
        int partId, byte localIndex, bool includeOwner, bool valid)
    {
        var rom = CreateCompositionFixture();
        var body = GbaRiderTexturePage.FirstPartList - RomBase;
        WriteU32(rom, body, (uint)partId);
        WriteU32(rom, body + 4, RomBase + DeckArtOffset);
        var pixels = partId == 8 ? 16 * 22 : 11 * 11;
        WriteLiteralDeck(rom, pixels);
        for (var i = 0; i < pixels; i++)
        {
            rom[DeckArtOffset + 5 + i + i / 8] = localIndex;
        }
        if (includeOwner)
        {
            // Part 4 uploads 196..203; part 9 uploads 128..139. Local 140
            // at base 244 must not wrap to the latter, even though it exists.
            WriteU32(rom, body + 12, partId == 8 ? 9u : 4u);
            WriteU32(rom, body + 16, RomBase + BodyArtOffset);
            WriteU32(rom, body + 20, RomBase + BodyPaletteOffset);
            WriteU32(rom, body + 24, 11);
        }

        var page = GbaRiderTexturePage.TryBuild(rom, GbaRiderTexturePage.FirstPartList);

        if (!valid)
        {
            Assert.Null(page);
            return;
        }
        Assert.NotNull(page);
        Assert.Equal(2, page.Value.Parts.Count);
        Assert.Equal(8, page.Value.Parts[0].Colours.Count);
        Assert.Equal(188, page.Value.Parts[0].PaletteBase);
        Assert.Equal(196, page.Value.Parts[1].PaletteBase);
        Assert.Equal((byte)196, page.Value.Indices[21]);
        Assert.Equal((ushort)0x0100, page.Value.Palette[196]);
    }

    /// <summary>Explicit selectors address the requested bank record rather than silently substituting the first deck.</summary>
    [Fact]
    public void ExplicitDeckSelectionUsesTheLastBoundedBankRecord()
    {
        var rom = CreateCompositionFixture();
        var first = GbaRiderTexturePage.DeckPartTable - RomBase;
        var last = first + (17 * 10 - 1) * 12;
        rom.AsSpan(first, 12).CopyTo(rom.AsSpan(last, 12));
        WriteU32(rom, first + 4, 0);

        Assert.Null(GbaRiderTexturePage.TryBuildRider(rom));
        var selected = GbaRiderTexturePage.TryBuildRider(rom, deckRow: 16, deckChoice: 9);
        Assert.NotNull(selected);
        Assert.Equal(28, selected.Value.Parts.Single(part => part.PartId == 10).Colours.Count);
    }

    /// <summary>Invalid selectors are rejected before arithmetic or ROM reads.</summary>
    /// <param name="row">The requested bank row.</param>
    /// <param name="choice">The requested choice within that row.</param>
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(17, 0)]
    [InlineData(int.MaxValue, 0)]
    [InlineData(0, -1)]
    [InlineData(0, 10)]
    [InlineData(0, int.MaxValue)]
    public void InvalidDeckSelectorsCannotReadTheRom(int row, int choice)
    {
        Assert.Null(GbaRiderTexturePage.TryBuildRider([], deckRow: row, deckChoice: choice));
    }

    /// <summary>Malformed palette declarations and local texels cannot publish truncated or wrapped deck colours.</summary>
    /// <param name="fault">One independently malformed palette or visible local texel.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void MalformedDeckPalettesAreRejected(int fault)
    {
        var rom = CreateCompositionFixture();
        var sizes = GbaRiderTexturePage.PaletteSizeTable - RomBase;
        switch (fault)
        {
            case 0: WriteU32(rom, sizes + 6 * 4, 0); break;
            case 1: WriteU32(rom, sizes + 6 * 4, uint.MaxValue); break;
            case 2: WriteU32(rom, sizes, uint.MaxValue); break;
            case 3:
                WriteU32(rom, sizes + 6 * 4, 49);
                WriteU32(rom, GbaRiderTexturePage.DeckPartTable - RomBase + 8, RomBase + DeckArtOffset - 98);
                break;
            case 4:
                WriteU32(rom, GbaRiderTexturePage.DeckPartTable - RomBase + 8, RomBase + DeckArtOffset - 54);
                break;
            case 5: rom[DeckArtOffset + 5] = 28; break;
        }

        Assert.Null(GbaRiderTexturePage.TryBuildRider(rom));
    }

    /// <summary>A valid short stream cannot count as a complete deck, and invalid table records cannot become another part.</summary>
    /// <param name="fault">A truncated table, wrong part, invalid pointer or short decoded rectangle.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void IncompleteDeckArtIsRejected(int fault)
    {
        var rom = CreateCompositionFixture();
        var entry = GbaRiderTexturePage.DeckPartTable - RomBase;
        var bodyAddress = GbaRiderTexturePage.FirstPartList;
        switch (fault)
        {
            case 0:
                // Keep a valid body list before the truncated bank so its own
                // bounds cannot mask the deck-record boundary under test.
                rom.AsSpan(bodyAddress - RomBase, 24).CopyTo(rom.AsSpan(0x100, 24));
                WriteU32(rom, 0x104, RomBase + 0x200);
                WriteU32(rom, 0x108, RomBase + 0x180);
                bodyAddress = RomBase + 0x100;
                rom = rom[..(entry + 11)];
                break;
            case 1: WriteU32(rom, entry, 9); break;
            case 2: WriteU32(rom, entry + 8, uint.MaxValue); break;
            case 3: WriteLiteralDeck(rom, 42); break;
        }

        Assert.Null(GbaRiderTexturePage.TryBuildRider(rom, bodyAddress));
    }

    /// <summary>Pins the actual issue fixture's part-10 artwork, authored deck UVs and unchanged masked geometry.</summary>
    [CorpusFact]
    public void TheIssueFixtureDeckCoversItsAuthoredUvsAndKeepsBodyTransparency()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (2002-1-12, GBA - Final)", Rom);
        Assert.SkipWhen(path == null, "THPS3 GBA issue ROM sample not available");
        var rom = File.ReadAllBytes(path);
        Assert.Equal("59ED9DC1FF97F5A96D72D1DCFFB14C84A2D68AEE6155FCCD88D497B962860064",
            Convert.ToHexString(SHA256.HashData(rom)));
        var body = GbaRiderTexturePage.TryBuild(rom, GbaRiderTexturePage.FirstPartList);
        var page = GbaRiderTexturePage.TryBuildRider(rom);
        Assert.NotNull(body);
        Assert.NotNull(page);
        Assert.Equal(9, page.Value.Parts.Count);
        var deck = page.Value.Parts.Single(part => part.PartId == 10);
        Assert.Equal((43, 0, 21, 42, 208), (deck.X, deck.Y, deck.Width, deck.Height, deck.PaletteBase));
        Assert.Equal(28, deck.Colours.Count);
        Assert.Equal((ushort)0x885A, deck.Colours[26]);
        Assert.Equal((ushort)0x94BB, deck.Colours[27]);
        Assert.Equal("106BF0DD161641ADE25F8F2CE64DCA16E602C5A9D8721BDC54A4016EDF4A7DB0",
            Convert.ToHexString(SHA256.HashData(deck.Pixels.AsSpan(0, 21 * 42))));

        var model = GbaThps3RiderModel.TryLocate(rom);
        Assert.NotNull(model);
        Assert.Equal(115, model.Rider.Part0Verts);
        Assert.Equal(24, model.Rider.Part1Verts);
        var deckFaces = GbaThps3RiderModel.ReadFaces(rom, model).Where(face => face.Part == 1).ToArray();
        Assert.Equal(28, deckFaces.Length);
        foreach (var face in deckFaces)
        {
            foreach (var uv in new[] { face.T0, face.T1, face.T2 })
            {
                Assert.InRange(uv.U / 4, 43, 63);
                Assert.InRange(uv.V / 4, 0, 41);
                Assert.NotEqual(0, page.Value.Indices[uv.V / 4 * 64 + uv.U / 4]);
            }
            var centreX = (face.T0.U + face.T1.U + face.T2.U) / 12;
            var centreY = (face.T0.V + face.T1.V + face.T2.V) / 12;
            Assert.NotEqual(0, page.Value.Indices[centreY * 64 + centreX]);
        }

        var native = new GbaThps3RiderNativeSource(
            rom.AsSpan(model.DirectoryOffset, GbaThps3RiderModel.DirectoryRecordSize).ToArray(), rom);
        var document = ModelDocument.CreateNative("rider", ModelSourceKind.GbaModel, native);
        GbaThps3RiderGeometryWriter.Populate(document, native);
        Assert.Equal(243, document.TriangleCount);
        Assert.Equal(14, document.Materials.Count);
        Assert.All(document.Materials, material => Assert.Equal(ModelAlphaMode.Mask, material.AlphaMode));
        using var image = Image.Load<Rgba32>(Assert.Single(document.Textures).PngBytes!);
        var bodyRgba = body.Value.ToRgba();
        for (var y = 0; y < 64; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                if (x >= 43 && y < 42)
                {
                    Assert.Equal(255, image[x, y].A);
                }
                else
                {
                    var at = (y * 64 + x) * 4;
                    Assert.Equal(new Rgba32(bodyRgba[at], bodyRgba[at + 1], bodyRgba[at + 2], bodyRgba[at + 3]),
                        image[x, y]);
                }
            }
        }
        Assert.Contains(bodyRgba.Where((_, index) => index % 4 == 3), alpha => alpha == 0);
    }

    private static byte[] CreateCompositionFixture()
    {
        var rom = new byte[0x171000];
        uint[] sizes = [12, 24, 24, 8, 8, 4, 28, 8, 12];
        for (var i = 0; i < sizes.Length; i++)
        {
            WriteU32(rom, GbaRiderTexturePage.PaletteSizeTable - RomBase + i * 4, sizes[i]);
        }
        (int X, int Y, int W, int H, int Palette)[] layout =
        [
            (0, 0, 21, 21, 2), (21, 0, 11, 11, 3), (32, 0, 11, 11, 2), (21, 11, 11, 10, 7),
            (32, 11, 11, 10, 4), (0, 21, 43, 21, 1), (0, 42, 5, 11, 2), (0, 53, 5, 11, 5),
            (5, 42, 16, 22, 8), (21, 42, 43, 22, 0), (43, 0, 21, 42, 6)
        ];
        for (var i = 0; i < layout.Length; i++)
        {
            var at = GbaRiderTexturePage.LayoutTable - RomBase + i * 20;
            var r = layout[i];
            WriteU32(rom, at, (uint)r.X);
            WriteU32(rom, at + 4, (uint)r.Y);
            WriteU32(rom, at + 8, (uint)r.W);
            WriteU32(rom, at + 12, (uint)r.H);
            WriteU32(rom, at + 16, (uint)r.Palette);
        }
        var body = GbaRiderTexturePage.FirstPartList - RomBase;
        WriteU32(rom, body + 4, RomBase + BodyArtOffset);
        WriteU32(rom, body + 8, RomBase + BodyPaletteOffset);
        WriteU32(rom, body + 12, 11);
        WriteU32(rom, BodyArtOffset, 225u << 8);
        rom.AsSpan(BodyArtOffset + 4, 221).Fill(0x11);
        for (var i = 0; i < 24; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(BodyPaletteOffset + i * 2, 2), (ushort)(0x0100 + i));
        }
        var deck = GbaRiderTexturePage.DeckPartTable - RomBase;
        WriteU32(rom, deck, 10);
        WriteU32(rom, deck + 4, RomBase + DeckArtOffset);
        WriteU32(rom, deck + 8, RomBase + DeckPaletteOffset);
        for (var i = 0; i < 28; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(DeckPaletteOffset + i * 2, 2), (ushort)(0x0200 + i));
        }
        WriteLiteralDeck(rom, 21 * 42);
        return rom;
    }

    private static void WriteLiteralDeck(byte[] rom, int pixels)
    {
        WriteU32(rom, DeckArtOffset, (uint)(pixels << 8) | 0x10);
        var at = DeckArtOffset + 4;
        for (var i = 0; i < pixels;)
        {
            rom[at++] = 0; // BIOS LZ77 group of literal texels, independent of the production decoder.
            for (var literal = 0; literal < 8 && i < pixels; literal++, i++)
            {
                rom[at++] = (i % 3) switch { 0 => 0, 1 => 26, _ => 27 };
            }
        }
    }

    private static void WriteU32(byte[] rom, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(offset, 4), value);
    }

    private byte[]? Load()
    {
        var path = paths.FindSampleFile(Build, Rom);
        return path == null ? null : File.ReadAllBytes(path);
    }

    /// <summary>
    ///     The layout is a partition of the page, and the base rule is the
    ///     engine's: seed 128, then the palette sizes before the record's index.
    /// </summary>
    [CorpusFact]
    public void TheLayoutTilesThePageAndTheBasesFollowThePrefixSum()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS3 GBA ROM sample not available");

        var layout = GbaRiderTexturePage.ReadLayout(rom);
        Assert.Equal(11, layout.Count);
        Assert.Equal(
            [
                (0, 0, 21, 21, 2), (21, 0, 11, 11, 3), (32, 0, 11, 11, 2), (21, 11, 11, 10, 7),
                (32, 11, 11, 10, 4), (0, 21, 43, 21, 1), (0, 42, 5, 11, 2), (0, 53, 5, 11, 5),
                (5, 42, 16, 22, 8), (21, 42, 43, 22, 0), (43, 0, 21, 42, 6)
            ],
            layout);

        // No two rectangles overlap, and together they cover the page.
        var cover = new int[GbaRiderPage.Size * GbaRiderPage.Size];
        foreach (var (x, y, w, h, _) in layout)
        {
            for (var j = 0; j < h; j++)
            {
                for (var i = 0; i < w; i++)
                {
                    cover[(y + j) * GbaRiderPage.Size + x + i]++;
                }
            }
        }

        Assert.All(cover, c => Assert.True(c <= 1, "the layout should not overlap itself"));
        Assert.Equal(GbaRiderPage.Size * GbaRiderPage.Size, cover.Count(c => c == 1));

        Assert.Equal(
            [164, 188, 164, 236, 196, 140, 164, 204, 244, 128, 208],
            layout.Select(r => GbaRiderTexturePage.PaletteBase(rom, r.PaletteIndex)));
    }

    /// <summary>
    ///     Both storage forms decode. The four blits traced out of the running
    ///     engine carry these exact bases, which is what ties the rule to the game
    ///     rather than to the data.
    /// </summary>
    [CorpusFact]
    public void APageBuildsWithBothStorageForms()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS3 GBA ROM sample not available");

        var page = GbaRiderTexturePage.TryBuild(rom, GbaRiderTexturePage.FirstPartList);
        Assert.NotNull(page);
        var built = page.Value;

        Assert.Equal(8, built.Parts.Count);
        Assert.Equal([0, 1, 2, 3, 4, 5, 8, 9], built.Parts.Select(p => p.PartId).Order());

        // The traced blits: part 5 at 140, parts 0 and 2 at 164, part 10 at 208.
        Assert.Equal(140, built.Parts.Single(p => p.PartId == 5).PaletteBase);
        Assert.Equal(164, built.Parts.Single(p => p.PartId == 0).PaletteBase);
        Assert.Equal(164, built.Parts.Single(p => p.PartId == 2).PaletteBase);

        // Every part's texels land inside its own palette window.
        foreach (var part in built.Parts)
        {
            Assert.NotEmpty(part.Colours);
            for (var j = 0; j < part.Height; j++)
            {
                for (var i = 0; i < part.Width; i++)
                {
                    var local = part.Pixels[j * part.Width + i];
                    Assert.InRange(local, 0, part.Colours.Count - 1);
                    Assert.Equal(
                        (byte)(part.PaletteBase + local),
                        built.Indices[(part.Y + j) * GbaRiderPage.Size + part.X + i]);
                }
            }
        }

        // The page is real art, not a wash: most of it is painted, and it uses
        // colours from several parts' windows.
        var painted = built.Indices.Count(v => v != 0);
        Assert.InRange(painted, 2600, GbaRiderPage.Size * GbaRiderPage.Size);
        Assert.True(built.Palette.Count(c => c != 0) > 60, "several parts' palettes should be present");
    }

    [CorpusFact]
    public void EveryPartListInTheRomBuildsAPage()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS3 GBA ROM sample not available");

        var lists = GbaRiderTexturePage.FindPartLists(rom);
        Assert.Equal(29, lists.Count);
        Assert.Equal(GbaRiderTexturePage.FirstPartList, lists[0]);
        Assert.All(lists, address => Assert.NotNull(GbaRiderTexturePage.TryBuild(rom, address)));

        // The lists differ: characters share most parts and differ in a few, so
        // the pages must not all be the same image.
        var digests = lists
            .Select(a => Convert.ToHexString(SHA256.HashData(GbaRiderTexturePage.TryBuild(rom, a)!.Value.Indices)))
            .Distinct()
            .Count();
        Assert.True(digests > 1, "different part lists should build different pages");
    }

    [CorpusFact]
    public void TheRiderExportsWithThePageAttached()
    {
        var rom = Load();
        Assert.SkipWhen(rom == null, "THPS3 GBA ROM sample not available");

        var model = GbaThps3RiderModel.TryLocate(rom);
        Assert.NotNull(model);
        var record = rom.AsSpan(
            model.DirectoryOffset, GbaThps3RiderModel.DirectoryRecordSize).ToArray();
        var native = new GbaThps3RiderNativeSource(record, rom);
        var document = ModelDocument.CreateNative("rider", ModelSourceKind.GbaModel, native);
        GbaThps3RiderGeometryWriter.Populate(document, native);

        Assert.Single(document.Textures);
        Assert.All(document.Materials, m =>
        {
            Assert.NotNull(m.TextureIndex);
            Assert.Equal(ModelAlphaMode.Mask, m.AlphaMode);
            Assert.Equal(0.5f, m.AlphaCutoff);
            Assert.DoesNotContain("_debug", m.Name, StringComparison.Ordinal);
        });
        Assert.Equal(243, document.TriangleCount);
    }
}
