using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Texture.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins the front-end art of THPS3 through American Sk8land: menu backdrops
///     built from the same tiled art record their levels use, separated from the
///     levels by the GBA's own screen height.
/// </summary>
public sealed class GbaLaterScreenArtTests(TestPaths paths)
{
    /// <summary>build, expected screen count, expected widths.</summary>
    public static TheoryData<string, int, int[]> Carts => new()
    {
        { "Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", 1, [736] },
        { "Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", 1, [240] },
        { "Tony Hawk's Underground (2003-10-27, GBA - Final)", 3, [1200, 240, 240] },
        { "Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", 1, [1200] },
        { "Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", 1, [1856] }
    };

    private byte[]? Load(string build)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        return path == null ? null : File.ReadAllBytes(path);
    }

    [CorpusTheory]
    [MemberData(nameof(Carts))]
    public void EachLaterCartsMenuArtDecodesAndIsNeverALevel(string build, int count, int[] widths)
    {
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");

        var screens = GbaLaterScreenArt.Read(rom!);
        Assert.Equal(count, screens.Count);
        Assert.Equal(widths, screens.Select(static s => s.Width));
        Assert.All(screens, screen =>
        {
            // Only the height is the hardware's; a scrolling backdrop is wider.
            Assert.Equal(GbaLaterScreenArt.ScreenHeight, screen.Height);
            Assert.Equal(screen.Width * screen.Height * 4, screen.Rgba.Length);
            // Real art, not a cleared canvas: the compositor fills untouched
            // pixels with one flat colour, so a decoded screen has many more.
            var distinct = new HashSet<uint>();
            for (var i = 0; i < screen.Rgba.Length; i += 4)
            {
                distinct.Add(BitConverter.ToUInt32(screen.Rgba, i));
            }

            // A cleared canvas is one colour; THPS4's screen is a white logo
            // on black and honestly uses only fifteen.
            Assert.True(distinct.Count > 4, $"{screen.Name} has only {distinct.Count} colours");
        });

        // The gate really is the screen height: no record the level table owns
        // comes back, so menu art and level art never trade places.
        var levels = GbaLaterLevelArt.FindLevels(rom!).Select(static l => l.LevelRecordOffset).ToHashSet();
        Assert.All(screens, screen => Assert.DoesNotContain(screen.RecordOffset, levels));
    }

    /// <summary>
    ///     THPS2 packs its art as BIOS-LZ77 streams and Downhill Jam numbers its
    ///     own, so neither answers this reader — and the facade still returns each
    ///     cart's art, which is the point of having one.
    /// </summary>
    [CorpusFact]
    public void EveryCartInTheLineNowYieldsItsFrontEndArt()
    {
        var expected = new (string Build, int Screens)[]
        {
            ("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)", 13),
            ("Tony Hawk's Pro Skater 3 (2002-3-15, GBA - Final)", 1),
            ("Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)", 1),
            ("Tony Hawk's Underground (2003-10-27, GBA - Final)", 3),
            ("Tony Hawk's Underground 2 (2004-10-4, GBA - Final)", 1),
            ("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)", 1),
            ("Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)", 68)
        };

        foreach (var (build, screens) in expected)
        {
            var rom = Load(build);
            Assert.SkipWhen(rom == null, $"{build} ROM sample not available");
            Assert.Equal(screens, GbaScreenArt.Read(rom!).Count);
        }

        // Each reader answers only its own packaging.
        var thps2 = Load(expected[0].Build);
        var sk8 = Load(expected[5].Build);
        var dhj = Load(expected[6].Build);
        Assert.SkipWhen(thps2 == null || sk8 == null || dhj == null, "GBA ROM samples not available");
        Assert.Empty(GbaLaterScreenArt.Read(thps2!));
        Assert.Empty(GbaLaterScreenArt.Read(dhj!));
        Assert.Empty(GbaRomImages.ScanFullScreenImages(sk8!));
        Assert.Empty(GbaDhjImages.Read(sk8!));
    }

    /// <summary>
    ///     Sk8land's street scene carries legible shop signage and THPS3's carries
    ///     brand logos, which is how the decode was confirmed; the digests hold
    ///     those exact images.
    /// </summary>
    [CorpusTheory]
    [InlineData("Tony Hawk's American Sk8land (2005-10-18, GBA - Final)",
        "15434ce4b109ba451303e23c89e0ba655267e088a05cdd438b3ca96bec4ccfd7")]
    public void TheStreetSceneIsPinned(string build, string expected)
    {
        var rom = Load(build);
        Assert.SkipWhen(rom == null, $"{build} ROM sample not available");
        var screen = Assert.Single(GbaLaterScreenArt.Read(rom!));
        Assert.Equal(expected, Convert.ToHexStringLower(SHA256.HashData(screen.Rgba)));
    }
}
