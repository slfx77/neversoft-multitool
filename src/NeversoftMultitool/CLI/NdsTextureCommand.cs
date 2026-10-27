using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Texture.Nds;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Decodes the Vicarious Visions DS carts' textures to PNG.
///     A texture is split across two GOB files: a BANK holding the GX parameters
///     and palettes (<see cref="NdsTextureBank" />), and a separate texel blob the
///     loader names <c>.\%08x.texture.bin</c> from the bank record's id. This
///     command therefore works on the container — a <c>.gob</c> beside its
///     <c>.gfc</c>, or a <c>.nds</c> cart, which it opens and walks straight
///     through — so both halves are in hand.
/// </summary>
public static class NdsTextureCommand
{
    /// <summary>Creates the DS texture command with its existing input, output and reporting options.</summary>
    /// <returns>The command whose handler retains cancellation at each container-entry boundary.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.NdsTextureCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.NdsTextureCommand.Create.outputOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose") { Description = CliHelp.Get("CLI.Help.NdsTextureCommand.Create.verboseOption.Help") };

        var command = new Command("nds-texture", CliHelp.Get("CLI.Help.NdsTextureCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption),
                parseResult.GetValue(verboseOption),
                cancellationToken));
        });
        return command;
    }

    /// <summary>Discovers validated texture banks in the original container and exports their supported records.</summary>
    /// <param name="input">The cartridge or GOB path; GOB input retains its companion GFC lookup.</param>
    /// <param name="outputDir">The requested output directory, or null for the established sibling destination.</param>
    /// <param name="verbose">Whether to report each written or skipped record.</param>
    /// <param name="cancellationToken">Cancels before reading each container entry, not partway through a bank.</param>
    /// <returns>Zero when at least one texture is written; otherwise one.</returns>
    /// <exception cref="OperationCanceledException">Cancellation is observed at a container-entry boundary.</exception>
    /// <exception cref="IOException">An input or output operation fails outside the recoverable record policy.</exception>
    internal static int Execute(
        string input, string? outputDir, bool verbose, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsTexture.InputNotFound", Markup.Escape(input)));
            return 1;
        }

        using var container = NdsContainer.Open(input);
        if (container == null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsTexture.NoGOBContainerFoundPassA"));
            return 1;
        }

        var output = outputDir ?? Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(input)) ?? ".",
            Path.GetFileNameWithoutExtension(input) + "_textures");
        Directory.CreateDirectory(output);

        // Index the container's texel blobs by the id their name encodes, so a bank
        // record resolves without re-hashing anything.
        var byPixelId = new Dictionary<uint, ArchiveEntry>();
        foreach (var entry in container.Entries)
        {
            var name = entry.Name;
            if (!name.EndsWith(".texture.bin", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (uint.TryParse(name.AsSpan(0, Math.Min(8, name.Length)),
                    NumberStyles.HexNumber, null, out var id))
            {
                byPixelId[id] = entry;
            }
        }

        // Gets the declared companion size for the original pixel-file identifier, or null when absent.
        long? PixelLength(uint id)
        {
            return byPixelId.TryGetValue(id, out var e) ? e.Size : null;
        }

        // Reads the original pixel-file companion through the container, or returns null when absent.
        byte[]? ReadTexels(uint id)
        {
            return byPixelId.TryGetValue(id, out var entry) ? container.ReadEntry(entry) : null;
        }

        // Reports the completed PNG path and decoded dimensions/format with the existing verbose layout.
        void ReportWritten(NdsTextureEntry texture, string path)
        {
            if (verbose)
            {
                AnsiConsole.MarkupLine(
                    $"  {Markup.Escape(Path.GetFileName(path))} " +
                    $"[grey]{texture.Width}x{texture.Height} {texture.Format}[/]");
            }
        }

        // Reports the skipped record identifier and unchanged recoverable decoder/companion diagnostic.
        void ReportSkipped(NdsTextureEntry texture, Exception error)
        {
            if (verbose)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.NdsTexture.Skip",
                    texture.PixelId,
                    Markup.Escape(error.Message)));
            }
        }

        var banks = 0;
        var written = 0;
        var missing = 0;
        var skipped = 0;

        foreach (var entry in container.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] data;
            try
            {
                data = container.ReadEntry(entry);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                continue;
            }

            if (!NdsTextureBank.TryParseValidated(data, PixelLength, out var textures))
            {
                continue;
            }

            banks++;
            var stem = Path.GetFileNameWithoutExtension(entry.Name);
            var result = NdsTextureOutput.WritePngs(textures, ReadTexels, output, stem,
                skipUnsupported: true, onWritten: ReportWritten, onSkipped: ReportSkipped);
            written += result.Written;
            missing += result.Missing;
            skipped += result.Unsupported;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.NdsTexture.DecodedTexturesFromBanks",
            written,
            banks,
            missing > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsTexture.MissingTexelBlobs", missing) : "",
            skipped > 0 ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.NdsTexture.Unsupported", skipped) : ""));
        return written > 0 ? 0 : 1;
    }
}
