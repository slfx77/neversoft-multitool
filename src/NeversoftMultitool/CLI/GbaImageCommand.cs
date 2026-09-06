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
        var inputArgument = new Argument<string>("input")
        {
            Description = "Path to a GBA ROM (Vicarious Visions Tony Hawk line)"
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = "Output directory for the extracted PNG images"
        };
        var verboseOption = new Option<bool>("-v", "--verbose") { Description = "List each extracted image" };

        var command = new Command("gba-image", "Extract full-screen BIOS-LZ77 images from a GBA ROM to PNG");
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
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
            AnsiConsole.MarkupLine($"[red]Error:[/] File not found: {Markup.Escape(input)}");
            return 1;
        }

        byte[] rom;
        try
        {
            rom = File.ReadAllBytes(input);
        }
        catch (IOException ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }

        var images = GbaScreenArt.Read(rom);
        var decks = GbaSpriteArt.ExtractDecks(rom);
        var portraits = GbaSpriteArt.ExtractPortraits(rom);
        var venues = GbaSpriteArt.ExtractVenuePhotos(rom);
        var props = GbaDhjSprites.Read(rom);
        if (images.Count == 0 && decks.Count == 0 && portraits.Count == 0 && venues.Count == 0
            && props.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No extractable image art found[/] in this ROM");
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
                AnsiConsole.MarkupLine($"  {image.Name}.png  {image.Width}x{image.Height}");
        }

        if (decks.Count > 0)
            Directory.CreateDirectory(Path.Combine(dir, "decks"));
        foreach (var deck in decks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageWriter.WritePng(
                Path.Combine(dir, "decks", $"deck_{deck.Index:D3}.png"),
                GbaSpriteArt.GbaDeck.Width, GbaSpriteArt.GbaDeck.Height, deck.Rgba);
        }

        if (portraits.Count > 0)
            Directory.CreateDirectory(Path.Combine(dir, "portraits"));
        foreach (var portrait in portraits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageWriter.WritePng(
                Path.Combine(dir, "portraits", $"portrait_{portrait.Index:D2}.png"),
                GbaSpriteArt.GbaPortrait.Size, GbaSpriteArt.GbaPortrait.Size, portrait.Rgba);
        }

        if (venues.Count > 0)
            Directory.CreateDirectory(Path.Combine(dir, "venues"));
        foreach (var venue in venues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageWriter.WritePng(
                Path.Combine(dir, "venues", $"venue_{venue.LevelIndex}_{venue.Slot}.png"),
                GbaSpriteArt.GbaVenuePhoto.Size, GbaSpriteArt.GbaVenuePhoto.Size, venue.Rgba);
        }

        if (props.Count > 0)
            Directory.CreateDirectory(Path.Combine(dir, "props"));
        foreach (var prop in props)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageWriter.WritePng(
                Path.Combine(dir, "props", prop.Name + ".png"), prop.Size, prop.Size, prop.Rgba);
        }

        AnsiConsole.MarkupLine(
            $"Extracted [green]{images.Count}[/] screens, [green]{decks.Count}[/] decks, "
            + $"[green]{portraits.Count}[/] portraits, [green]{venues.Count}[/] venue photos, "
            + $"[green]{props.Count}[/] prop frames "
            + $"to [green]{Markup.Escape(dir)}[/]");
        return 0;
    }
}
