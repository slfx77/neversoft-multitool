// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps1SkaterCardsTests(TestPaths paths)
{
    // Read directly from the retail menu's name strips, then matched to the face rectangles in map 24.
    private static readonly (string Name, int X, int Y)[] Portraits =
    [
        ("Tony Hawk", 0, 8), ("Bob Burnquist", 40, 8), ("Geoff Rowley", 80, 8), ("Bucky Lasek", 120, 8),
        ("Chad Muska", 0, 48), ("Kareem Campbell", 40, 48), ("Andrew Reynolds", 80, 48), ("Rune Glifberg", 120, 48),
        ("Jamie Thomas", 0, 88), ("Elissa Steamer", 120, 88)
    ];

    [CorpusFact]
    public void NamedFacesContainEveryPixelFromTheirOriginalSelectGridRectangle()
    {
        var token = TestContext.Current.CancellationToken;
        var rom = File.ReadAllBytes(Cartridge());
        var screen = GbcThps1ScreenCatalog.Load(rom, token).Render(24, token);
        var cards = GbcThps1SkaterCards.Read(rom, token);
        Assert.Equal(Portraits.Length, cards.Count);
        for (var index = 0; index < Portraits.Length; index++)
        {
            var (name, x, y) = Portraits[index];
            var actor = cards[index];
            Assert.Equal(name, actor.Name);
            Assert.Equal((32, 32), (actor.Image.Width, actor.Image.Height));
            for (var row = 0; row < 32; row++)
            {
                var source = screen.Pixels.Span.Slice(((y + row) * screen.Width + x) * 4, 128);
                Assert.True(source.SequenceEqual(actor.Image.Pixels.Span.Slice(row * 128, 128)));
            }
        }
    }

    [CorpusTheory]
    [InlineData("file")]
    [InlineData("folder")]
    [InlineData("archive")]
    public async Task PortableCommandExportsTenNamedPortraits(string route)
    {
        var rom = Cartridge();
        var temp = Directory.CreateTempSubdirectory("nmt-gbc1-select-");
        try
        {
            var source = route == "folder" ? Path.GetDirectoryName(rom)! : rom;
            if (route == "archive")
            {
                source = Path.Combine(temp.FullName, "game.zip");
                using var zip = ZipFile.Open(source, ZipArchiveMode.Create);
                zip.CreateEntryFromFile(rom, "cartridge/" + Path.GetFileName(rom));
            }

            var destination = Path.Combine(temp.FullName, "portraits");
            var command = ActorThumbnailsCommand.Create().Parse([source, "-o", destination, "--size", "32"]);
            Assert.Empty(command.Errors);
            var result = await command.InvokeAsync(new InvocationConfiguration
            {
                Output = TextWriter.Null, Error = TextWriter.Null, EnableDefaultExceptionHandler = false
            }, TestContext.Current.CancellationToken);
            Assert.Equal(0, result);
            var outputNames = Directory.GetFiles(destination, "*.png").Select(Path.GetFileNameWithoutExtension)
                .Order(StringComparer.Ordinal);
            Assert.Equal(["burnquist", "campbell", "glifberg", "hawk", "lasek", "muska", "reynolds", "rowley",
                "steamer", "thomas"], outputNames);
            using var image = Image.Load<Rgba32>(Path.Combine(destination, "hawk.png"));
            Assert.Equal((32, 32), (image.Width, image.Height));
            Assert.Equal(new Rgba32(0xB5, 0x73, 0x42, 0xFF), image[10, 9]);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private string Cartridge()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater (2000-3, GBC - Final)");
        Assert.SkipWhen(path is null, "Original THPS1 Game Boy Color cartridge unavailable.");
        return path!;
    }
}
