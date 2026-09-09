using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Texture.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

/// <summary>
///     Pins Downhill Jam's front-end art: the resource table it lives in, the
///     240x160 screens it yields, and the measurement that decided where a padded
///     image's palette begins.
/// </summary>
public sealed class GbaDhjImagesTests(TestPaths paths)
{
    private const string DhjBuild = "Tony Hawk's Downhill Jam (2006-11-7, GBA - Final)";
    private const string Thps2Build = "Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)";

    private byte[]? Load(string build)
    {
        var path = paths.FindSampleFiles(build, "*.gba").FirstOrDefault();
        return path == null ? null : File.ReadAllBytes(path);
    }

    [Fact]
    public void TheResourceTableClosesAndEveryCompressedEntryCarriesItsMagic()
    {
        var rom = Load(DhjBuild);
        Assert.SkipWhen(rom == null, "Downhill Jam GBA ROM sample not available");

        var resources = GbaDhjResources.Read(rom);
        Assert.Equal(341, resources.Count);
        Assert.Equal(Enumerable.Range(0, 341), resources.Select(static r => r.Index));
        Assert.Equal(210, resources.Count(static r => r.Kind == GbaDhjResources.RawKind));
        Assert.Equal(131, resources.Count(static r => r.IsCompressed));

        // Every entry addresses real ROM, and every compressed one expands.
        Assert.All(resources, resource =>
        {
            Assert.InRange(resource.DataOffset, 0, rom.Length - resource.Size);
            var expanded = GbaDhjResources.TryExpand(rom, resource);
            Assert.NotNull(expanded);
            if (!resource.IsCompressed)
            {
                Assert.Equal(resource.Size, expanded.Length);
            }
            else
            {
                Assert.True(expanded.Length > 0);
            }
        });
    }

    [Fact]
    public void TheFrontEndArtIsSixtyEightFullScreenImages()
    {
        var rom = Load(DhjBuild);
        Assert.SkipWhen(rom == null, "Downhill Jam GBA ROM sample not available");

        var screens = GbaDhjImages.Read(rom);
        Assert.Equal(68, screens.Count);
        Assert.Equal(0x01A, screens[0].ResourceIndex);
        Assert.Equal(0x0AA, screens[^1].ResourceIndex);
        Assert.All(screens, screen =>
        {
            Assert.Equal(256, screen.Palette.Length);
            Assert.Equal(GbaDhjImages.Width * GbaDhjImages.Height, screen.Indices.Length);
            Assert.Equal(GbaDhjImages.Width * GbaDhjImages.Height * 4, screen.ToRgba().Length);
        });

        // Most are exactly palette plus pixels; the rest carry trailing pad.
        Assert.Equal(38, screens.Count(static s => s.TrailingBytes == 0));
        Assert.Equal(6, screens.Count(static s => s.TrailingBytes == 1));
        Assert.Equal(24, screens.Count(static s => s.TrailingBytes == 16));

        var digest = SHA256.Create();
        foreach (var screen in screens)
        {
            var rgba = screen.ToRgba();
            digest.TransformBlock(rgba, 0, rgba.Length, null, 0);
        }

        digest.TransformFinalBlock([], 0, 0);
        Assert.Equal(
            "a336c0247971e06a400773fc08ec5905669b5645fb9423faa2fd7e1cf93e1c72",
            Convert.ToHexStringLower(digest.Hash!));
    }

    /// <summary>
    ///     The measurement behind the layout. A padded image can be read with its
    ///     extra bytes as a header instead of as trailing pad, and one such file
    ///     looked convincing that way by eye. Horizontal continuity settles it:
    ///     reading forward from zero is the smoother of the two on every padded
    ///     file but a pair of sparse portraits, where the measure has little to
    ///     work with.
    /// </summary>
    [Fact]
    public void ReadingForwardFromZeroIsTheContinuousLayout()
    {
        var rom = Load(DhjBuild);
        Assert.SkipWhen(rom == null, "Downhill Jam GBA ROM sample not available");

        var forwardWins = 0;
        var padded = 0;
        foreach (var screen in GbaDhjImages.Read(rom).Where(static s => s.TrailingBytes > 0))
        {
            padded++;
            var expanded = GbaDhjResources.TryExpand(rom, GbaDhjResources.Read(rom)[screen.ResourceIndex])!;
            var asHeader = new ushort[256];
            for (var i = 0; i < asHeader.Length; i++)
            {
                asHeader[i] = (ushort)(expanded[screen.TrailingBytes + i * 2]
                                       | (expanded[screen.TrailingBytes + i * 2 + 1] << 8));
            }

            if (Roughness(screen.Indices, screen.Palette) <= Roughness(screen.Indices, asHeader))
            {
                forwardWins++;
            }
        }

        Assert.Equal(30, padded);
        Assert.Equal(28, forwardWins);
    }

    [Fact]
    public void EachCartsArtIsReadTheWayThatCartPacksIt()
    {
        var dhj = Load(DhjBuild);
        var thps2 = Load(Thps2Build);
        Assert.SkipWhen(dhj == null || thps2 == null, "GBA ROM samples not available");

        // The two packagings are disjoint: neither scanner sees the other's cart.
        Assert.Empty(GbaRomImages.ScanFullScreenImages(dhj));
        Assert.Empty(GbaDhjImages.Read(thps2));
        Assert.False(GbaDhjImages.IsSupported(thps2));
        Assert.True(GbaDhjImages.IsSupported(dhj));

        // The facade returns each cart's screens whichever way they are packed.
        Assert.Equal(68, GbaScreenArt.Read(dhj).Count);
        Assert.Equal(13, GbaScreenArt.Read(thps2).Count);
        Assert.All(GbaScreenArt.Read(dhj), screen =>
        {
            Assert.StartsWith("dhj_image_", screen.Name, StringComparison.Ordinal);
            Assert.Equal(GbaScreenArt.Width * GbaScreenArt.Height * 4, screen.Rgba.Length);
        });
    }

    /// <summary>Mean channel step between horizontally adjacent drawn pixels.</summary>
    private static double Roughness(byte[] indices, ushort[] palette)
    {
        var total = 0L;
        var counted = 0;
        for (var y = 0; y < GbaDhjImages.Height; y += 3)
        {
            var row = y * GbaDhjImages.Width;
            for (var x = 0; x < GbaDhjImages.Width - 1; x++)
            {
                var left = indices[row + x];
                var right = indices[row + x + 1];
                if (left == 0 || right == 0)
                {
                    continue;
                }

                var a = palette[left];
                var b = palette[right];
                total += Math.Abs((a & 0x1F) - (b & 0x1F))
                         + Math.Abs(((a >> 5) & 0x1F) - ((b >> 5) & 0x1F))
                         + Math.Abs(((a >> 10) & 0x1F) - ((b >> 10) & 0x1F));
                counted++;
            }
        }

        return counted == 0 ? 0 : total / (double)counted;
    }
}