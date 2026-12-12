using System.CommandLine;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture.Gba;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Extracts the full-screen menu / title / logo images from a GBA Tony Hawk
///     cartridge to PNG. The Vicarious Visions carts store theirs as BIOS-LZ77
///     streams located by content (a stream decoding to 240x160 paletted bytes),
///     so no filename table is needed; see <see cref="GbaRomImages" />. Downhill
///     Jam's Visual Impact engine numbers its art instead, and it is read out of
///     the cartridge's own resource table; see <see cref="GbaDhjImages" />.
/// </summary>
public static class GbaImageCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.GbaImageCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.GbaImageCommand.Create.outputOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose") { Description = CliHelp.Get("CLI.Help.GbaImageCommand.Create.verboseOption.Help") };

        var command = new Command("gba-image", CliHelp.Get("CLI.Help.GbaImageCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            using var catalogScope = CliHelp.Use(strings);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption),
                parseResult.GetValue(verboseOption),
                cancellationToken));
        });
        return command;
    }

    internal static int Execute(
        string input, string? outputDir, bool verbose, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.FileNotFound", Markup.Escape(input)));
            return 1;
        }

        byte[] rom;
        try
        {
            rom = File.ReadAllBytes(input);
        }
        catch (IOException ex)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.Error", Markup.Escape(ex.Message)));
            return 1;
        }

        var images = GbaScreenArt.Read(rom);
        var decks = GbaSpriteArt.ExtractDecks(rom);
        var portraits = GbaSpriteArt.ExtractPortraits(rom);
        var venues = GbaSpriteArt.ExtractVenuePhotos(rom);
        var props = GbaDhjSprites.Read(rom);
        if (images.Count == 0 && decks.Count == 0 && portraits.Count == 0 && venues.Count == 0 && props.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaImage.EmptyInput"));
            return 0;
        }

        var dir = outputDir ?? Path.Combine("TestOutput", Path.GetFileNameWithoutExtension(input) + "-gba-images");
        Directory.CreateDirectory(dir);
        foreach (var image in images)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(dir, image.Name + ".png");
            ImageWriter.WritePng(path, image.Width, image.Height, image.Rgba);
            if (verbose)
            {
                AnsiConsole.MarkupLine($"  {image.Name}.png");
            }
        }

        if (decks.Count > 0)
        {
            Directory.CreateDirectory(Path.Combine(dir, "decks"));
        }

        foreach (var deck in decks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageWriter.WritePng(
                Path.Combine(dir, "decks", $"deck_{deck.Index:D3}.png"),
                GbaSpriteArt.GbaDeck.Width, GbaSpriteArt.GbaDeck.Height, deck.Rgba);
        }

        if (portraits.Count > 0)
        {
            Directory.CreateDirectory(Path.Combine(dir, "portraits"));
        }

        foreach (var portrait in portraits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageWriter.WritePng(
                Path.Combine(dir, "portraits", $"portrait_{portrait.Index:D2}.png"),
                GbaSpriteArt.GbaPortrait.Size, GbaSpriteArt.GbaPortrait.Size, portrait.Rgba);
        }

        if (venues.Count > 0)
        {
            Directory.CreateDirectory(Path.Combine(dir, "venues"));
        }

        foreach (var venue in venues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageWriter.WritePng(
                Path.Combine(dir, "venues", $"venue_{venue.LevelIndex}_{venue.Slot}.png"),
                GbaSpriteArt.GbaVenuePhoto.Size, GbaSpriteArt.GbaVenuePhoto.Size, venue.Rgba);
        }

        if (props.Count > 0)
        {
            var propsDirectory = Path.Combine(dir, "props");
            Directory.CreateDirectory(propsDirectory);
            foreach (var prop in props)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ImageWriter.WritePng(Path.Combine(propsDirectory, prop.Name + ".png"), prop.Size, prop.Size, prop.Rgba);
            }
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Mobile.GbaImage.Completed",
            images.Count, decks.Count, portraits.Count, venues.Count, Markup.Escape(dir)));
        if (props.Count > 0)
        {
            CliHelp.WriteMarkup(CliHelp.Catalog, "CLI.Mobile.GbaImage.PropFrames", props.Count);
        }
        return 0;
    }
}
