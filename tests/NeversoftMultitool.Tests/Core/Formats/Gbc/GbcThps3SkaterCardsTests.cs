// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3SkaterCardsTests(TestPaths paths)
{
    [CorpusFact]
    public void OriginalMenuOrderAndBothPaletteLayersArePreserved()
    {
        // The pixel examples use independent tile ordering and RGB555 decoding of the original card streams.
        (string Name, int X, int Y, int Sprite)[] expected =
        [
            ("Tony Hawk", 20, 46, 0x08086B), ("Steve Caballero", 14, 11, 0x211010),
            ("Kareem Campbell", 22, 10, 0x211908), ("Rune Glifberg", 19, 21, 0x420821),
            ("Eric Koston", 16, 10, 0x291910), ("Bucky Lasek", 14, 20, 0x101052),
            ("Bam Margera", 21, 10, 0x101010), ("Rodney Mullen", 22, 8, 0x4A2919),
            ("Chad Muska", 15, 11, 0x10296B), ("Andrew Reynolds", 16, 26, 0x101010),
            ("Geoff Rowley", 9, 22, 0x6B0819), ("Elissa Steamer", 1, 1, 0x4A4A4A),
            ("Jamie Thomas", 12, 25, 0x290800)
        ];
        var token = TestContext.Current.CancellationToken;
        var source = new FileSystemAssetSource(Cartridge());
        var cards = GbcSkaterCards.Read(source, token);
        Assert.Equal(expected.Length, cards.Count);
        Assert.Equal(13, cards.Select(card => card.Id).Distinct(StringComparer.Ordinal).Count());
        for (var i = 0; i < expected.Length; i++)
        {
            var (name, x, y, color) = expected[i];
            var card = cards[i];
            Assert.Equal(name, card.Name);
            Assert.Equal((40, 96), (card.Image.Width, card.Image.Height));
            var pixel = card.Image.Pixels.Span.Slice((y * 40 + x) * 4, 4);
            Assert.Equal(color, pixel[0] << 16 | pixel[1] << 8 | pixel[2]);
            Assert.Equal(255, pixel[3]);
        }

        // CGB OBJ color zero leaves the original colored background pixel unchanged.
        var backgroundPixel = cards[0].Image.Pixels.Span.Slice((13 * 40 + 17) * 4, 4);
        Assert.True(backgroundPixel.SequenceEqual(new byte[] { 230, 123, 49, 255 }));
        var changed = source.ReadBytes();
        changed[^1] ^= 1;
        Assert.Empty(GbcThps3SkaterCards.Read(changed, token));
    }

    [CorpusFact]
    public async Task PublicThumbnailCommandExportsTheThirteenNamedCards()
    {
        const string prefix = "nmt-thps3-gbc-card-test-";
        var destination = Directory.CreateTempSubdirectory(prefix);
        try
        {
            using var stdout = new StringWriter(CultureInfo.InvariantCulture);
            using var stderr = new StringWriter(CultureInfo.InvariantCulture);
            var command = ActorThumbnailsCommand.Create().Parse([Cartridge(), "-o", destination.FullName]);
            Assert.Empty(command.Errors);
            var code = await command.InvokeAsync(new InvocationConfiguration
            {
                Output = stdout, Error = stderr, EnableDefaultExceptionHandler = false
            }, TestContext.Current.CancellationToken);

            Assert.True(code == 0, stderr.ToString());
            var names = destination.GetFiles("*.png").Select(file => file.Name).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "campbell.png", "caballero.png", "glifberg.png", "hawk.png", "koston.png",
                "lasek.png", "margera.png", "mullen.png", "muska.png", "reynolds.png", "rowley.png", "steamer.png",
                "thomas.png" }.Order(StringComparer.Ordinal), names);
        }
        finally
        {
            TestDirectoryCleanup.Delete(destination.FullName, Path.GetTempPath(), prefix);
        }
    }

    private string Cartridge()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(path == null, "Original THPS3 Game Boy Color cartridge unavailable.");
        return path;
    }
}
