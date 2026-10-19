using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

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