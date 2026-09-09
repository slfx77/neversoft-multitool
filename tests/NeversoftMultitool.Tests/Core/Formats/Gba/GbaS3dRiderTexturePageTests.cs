using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the THUG / THUG2 / Sk8land rider pages: THPS4's mechanism with each
///     cart's own precomputed base table, whole-page RLE parts, and one pro's
///     outfit plus deck.
/// </summary>
public sealed class GbaS3DRiderTexturePageTests(TestPaths paths)
{
    public static TheoryData<string, string, int[], int[], int[], int, int> Carts => new()
    {
        {
            "Tony Hawk's Underground (2003-10-27, GBA - Final)", "BTOE",
            [24, 8, 16, 16, 8, 24], [160, 184, 192, 208, 224, 232],
            [16, 26, 1, 43, 19, 1, 1, 1, 4, 27], 166, 4041
        },
        {
            "Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", "B2TE",
            [24, 8, 16, 16, 8, 24], [160, 184, 192, 208, 224, 232],
            [15, 18, 1, 14, 11, 1, 1, 1, 11], 83, 3986
        },
        {
            "Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", "BH9E",
            [16, 8, 16, 16, 16, 24], [160, 176, 184, 200, 216, 232],
            [12, 66, 1, 28, 26, 0, 0, 1, 48, 9], 162, 3898
        }
    };

    private byte[]? Load(string build)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        return path == null ? null : File.ReadAllBytes(path);
    }

    /// <summary>
    ///     Each cart's profile closes on its own image — the bases are the
    ///     seed-160 prefix sums of the sizes, and they fill the palette exactly —
    ///     and every art stream any option or deck names is one whole RLE page.
    /// </summary>
    [CorpusTheory]
    [MemberData(nameof(Carts))]
    public void TheProfileClosesAndEveryStreamIsAWholePage(
        string build, string code, int[] sizes, int[] bases, int[] options, int distinctArts, int painted)
    {
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        var profile = GbaS3DRiderTexturePage.Locate(rom);
        Assert.NotNull(profile);
        Assert.Equal(code, profile.GameCode);
        Assert.Equal(sizes, GbaS3DRiderTexturePage.Sizes(rom, profile));
        Assert.Equal(bases, GbaS3DRiderTexturePage.Bases(rom, profile).Take(6));
        Assert.Equal(256, bases[5] + sizes[5]);

        // The other two profiles do not close on this image.
        foreach (var other in GbaS3DRiderTexturePage.Profiles.Where(p => p != profile))
        {
            Assert.False(GbaS3DRiderTexturePage.ClosureHolds(rom, other), other.GameCode);
        }

        Assert.Equal(
            options,
            Enumerable.Range(0, profile.SlotCount).Select(s => GbaS3DRiderTexturePage.OptionCount(rom, profile, s)));

        var arts = new HashSet<uint>();
        for (var slot = 0; slot < profile.SlotCount; slot++)
        {
            for (var i = 0; i < GbaS3DRiderTexturePage.OptionCount(rom, profile, slot); i++)
            {
                var option = GbaS3DRiderTexturePage.ReadOption(rom, profile, slot, i);
                Assert.NotNull(option);
                foreach (var part in option.Value.Parts)
                {
                    arts.Add(part.Art);
                }
            }
        }

        for (var i = 0; i < profile.DeckCount; i++)
        {
            if (GbaS3DRiderTexturePage.ReadDeckEntry(rom, profile, i) is { } deck)
            {
                arts.Add(deck.Art);
            }
        }

        Assert.Equal(distinctArts, arts.Count);
        Assert.All(arts, art =>
        {
            var pixels = GbaS3DRiderTexturePage.TryReadPartPixels(rom, art);
            Assert.NotNull(pixels);
            Assert.Equal(GbaRiderPage.Size * GbaRiderPage.Size, pixels.Length);
        });

        // The first pro's page: body parts in the roster's order plus the deck.
        var page = GbaS3DRiderTexturePage.TryBuildRider(rom);
        Assert.NotNull(page);
        Assert.Equal([0, 3, 2, 1, 5], page.Value.Parts.Select(p => p.PartId));
        Assert.Equal(painted, page.Value.Indices.Count(v => v != 0));

        // Every painted texel lies in its own part's palette window, and the
        // window's colours are present.
        var sizeList = GbaS3DRiderTexturePage.Sizes(rom, profile);
        foreach (var part in page.Value.Parts)
        {
            Assert.Equal(sizeList[part.PartId], part.Colours.Count);
            foreach (var pixel in part.Pixels)
            {
                if (pixel != 0)
                {
                    Assert.InRange(pixel, 1, sizeList[part.PartId]);
                }
            }
        }
    }

    [CorpusTheory]
    [MemberData(nameof(Carts))]
    public void TheRiderExportsTexturedAndTheSinglePartModelsDoNot(
        string build, string code, int[] sizes, int[] bases, int[] options, int distinctArts, int painted)
    {
        _ = (code, sizes, bases, options, distinctArts, painted);
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        var models = GbaS3DModel.FindModels(rom);
        var rider = models.First(m => m.Parts.Count > 1);
        var single = models.First(m => m.Parts.Count == 1);

        var textured = Export(rom, rider);
        Assert.Single(textured.Textures);
        Assert.All(textured.Materials, m =>
        {
            Assert.NotNull(m.TextureIndex);
            Assert.DoesNotContain("_debug", m.Name, StringComparison.Ordinal);
        });

        var plain = Export(rom, single);
        Assert.Empty(plain.Textures);
        Assert.All(plain.Materials, m => Assert.EndsWith("_debug", m.Name, StringComparison.Ordinal));
    }

    private static ModelDocument Export(byte[] rom, GbaS3DModel.ModelInfo model)
    {
        var record = rom.AsSpan(model.Offset, GbaS3DModel.HeaderSize).ToArray();
        var native = new GbaS3DNativeSource(record, rom);
        var document = ModelDocument.CreateNative("rider", ModelSourceKind.GbaModel, native);
        GbaS3DGeometryWriter.Populate(document, native);
        return document;
    }
}