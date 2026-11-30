// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gbc;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2SkaterCardsTests(TestPaths paths)
{
    [CorpusFact]
    public void NativeSelectCardsHaveTheirOwnNamesFaceOverlayAndClothingPalette()
    {
        var token = TestContext.Current.CancellationToken;
        var cards = GbcThps2SkaterCards.Read(File.ReadAllBytes(Cartridge()), token);
        // Independent tile, row and OBJ composition from the original source tables.
        (string Name, int X, int Y, int Face, int Body)[] expected =
        [
            ("Tony Hawk", 19, 10, 0xFFE6C5, 0x212994), ("Bob Burnquist", 22, 12, 0xCE946B, 0),
            ("Steve Caballero", 33, 12, 0xC5845A, 0), ("Kareem Campbell", 21, 12, 0x7B3A10, 0xFFFFFF),
            ("Rune Glifberg", 17, 10, 0xE6A573, 0), ("Eric Koston", 19, 10, 0xD6945A, 0xFF8C00),
            ("Bucky Lasek", 23, 11, 0xE69C6B, 0), ("Rodney Mullen", 21, 10, 0xEFE6CE, 0xF7B53A),
            ("Chad Muska", 19, 20, 0xE6945A, 0), ("Andrew Reynolds", 26, 9, 0xFFE6C5, 0),
            ("Geoff Rowley", 28, 9, 0xFFE6C5, 0xE6A573), ("Elissa Steamer", 35, 11, 0x8C5A00, 0xFFA500),
            ("Jamie Thomas", 33, 9, 0xE69C5A, 0)
        ];
        Assert.Equal(expected.Length, cards.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            var row = expected[i];
            var card = cards[i];
            Assert.Equal(row.Name, card.Name);
            Assert.Equal((56, 112), (card.Image.Width, card.Image.Height));
            Assert.Equal(row.Face, Rgb(card.Image, row.X, row.Y));
            Assert.Equal(row.Body, Rgb(card.Image, 15, 50));
        }
        Assert.Empty(GbcThps2SkaterCards.Read(new byte[0x100000], token));
    }

    [CorpusFact]
    public async Task PublicThumbnailCommandExportsTheNamedCartridgeWithoutAWindow()
    {
        await VerifyCommand(Cartridge());
        await VerifyCommand(Path.GetDirectoryName(Cartridge())!);
    }

    [CorpusFact]
    public async Task OriginalMediaZipOpensThroughExploreAndExportsTheSameThirteenSkaters()
    {
        var rom = Cartridge();
        var zip = Path.ChangeExtension(rom, ".zip");
        for (var root = new DirectoryInfo(paths.SampleBuildsDir!); !File.Exists(zip) && root != null; root = root.Parent)
        {
            zip = Path.Combine(root.FullName, "Media", Path.GetFileName(Path.GetDirectoryName(rom))!,
                Path.ChangeExtension(Path.GetFileName(rom), ".zip"));
        }
        Assert.SkipWhen(!File.Exists(zip), "Original single-cartridge THPS2 Game Boy Color media ZIP unavailable.");
        await using (var source = new ExploreArchiveSource(zip))
        {
            var backend = source.BorrowBackend(includeCut: false, includeZip: true);
            Assert.NotNull(backend);
            var member = Assert.Single(backend.Entries);
            Assert.Equal(Path.GetFileName(rom), member.Name);
            var original = File.ReadAllBytes(rom);
            var archived = new ArchiveAssetSource(backend, member).ReadBytes();
            Assert.True(original.AsSpan().SequenceEqual(archived));
        }
        await VerifyCommand(zip);
    }

    private static async Task VerifyCommand(string path)
    {
        var outDir = Directory.CreateTempSubdirectory("nmt-gbc-artwork-");
        try
        {
            var result = ActorThumbnailsCommand.Create().Parse([path, "-o", outDir.FullName, "--size", "112"]);
            Assert.Empty(result.Errors);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var errors = new StringWriter(CultureInfo.InvariantCulture);
            var code = await result.InvokeAsync(new InvocationConfiguration
            {
                Output = output, Error = errors, EnableDefaultExceptionHandler = false
            }, TestContext.Current.CancellationToken);
            Assert.True(code == 0, errors.ToString());
            Assert.Equal(13, outDir.GetFiles("*.png").Length);
            Assert.True(File.Exists(Path.Combine(outDir.FullName, "hawk.png")));
            Assert.True(File.Exists(Path.Combine(outDir.FullName, "steamer.png")));
        }
        finally
        {
            outDir.Delete(true);
        }
    }

    [Fact]
    public async Task UnsupportedIncidentalCartridgeAllowsFolderFallbackAndExplicitCartridgeReportsTheSource()
    {
        var token = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("nmt-gbc-source-");
        try
        {
            var cartridge = Path.Combine(folder.FullName, "unknown.gbc");
            await File.WriteAllBytesAsync(cartridge, new byte[8], token);
            var target = Path.Combine(folder.FullName, "output");
            async Task<(int Code, string Error)> Run(string source)
            {
                var command = ActorThumbnailsCommand.Create().Parse([source, "-o", target]);
                using var error = new StringWriter(CultureInfo.InvariantCulture);
                var code = await command.InvokeAsync(new InvocationConfiguration
                {
                    Output = TextWriter.Null, Error = error, EnableDefaultExceptionHandler = false
                }, token);
                return (code, error.ToString().Trim());
            }

            var direct = await Run(cartridge);
            Assert.Equal(1, direct.Code);
            Assert.Contains("Game Boy Color cartridge", direct.Error, StringComparison.Ordinal);
            Assert.Contains("unknown.gbc", direct.Error, StringComparison.Ordinal);
            var incidental = await Run(folder.FullName);
            Assert.NotEqual(0, incidental.Code);
            Assert.DoesNotContain("Game Boy Color cartridge:", incidental.Error, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private string Cartridge()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Original THPS2 Game Boy Color cartridge unavailable.");
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(path == null, "Original THPS2 Game Boy Color cartridge unavailable.");
        return path!;
    }

    private static int Rgb(DecodedImage image, int x, int y)
    {
        var pixel = image.Pixels.Span.Slice((y * image.Width + x) * 4, 4);
        Assert.Equal(255, pixel[3]);
        return pixel[0] << 16 | pixel[1] << 8 | pixel[2];
    }
}
