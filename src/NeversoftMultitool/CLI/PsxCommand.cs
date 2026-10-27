using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Texture;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class PsxCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.PsxCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.PsxCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var subdirsOption = new Option<bool>("--subdirs")
        {
            Description = CliHelp.Get("CLI.Help.PsxCommand.Create.subdirsOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.PsxCommand.Create.verboseOption.Help")
        };
        var noDdsOption = new Option<bool>("--no-dds")
        {
            Description = CliHelp.Get("CLI.Help.PsxCommand.Create.noDdsOption.Help")
        };

        var command = new Command("psx", CliHelp.Get("CLI.Help.PsxCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(subdirsOption);
        command.Options.Add(verboseOption);
        command.Options.Add(noDdsOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption)!,
                parseResult.GetValue(subdirsOption),
                parseResult.GetValue(verboseOption),
                parseResult.GetValue(noDdsOption),
                cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool subdirs,
        bool verbose,
        bool noDds,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Psx.ErrorDirectoryNotFound", Markup.Escape(input)));
            return 1;
        }

        // Keep the established command boundary: directory-only, immediate children,
        // and the existing *.psx search pattern (no recursive or single-file expansion).
        var psxFiles = Directory.GetFiles(input, "*.psx");
        if (psxFiles.Length == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Psx.NoPsxFilesFoundInThe"));
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Psx.FoundPSXFileS", psxFiles.Length));

        var stopwatch = Stopwatch.StartNew();
        var totalTextures = 0;
        var totalWritten = 0;
        var errors = 0;

        foreach (var file in psxFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var filename = Path.GetFileName(file);
            var request = new TextureExtractionRequest(new FileSystemAssetSource(file), filename, filename,
                TextureFileFormat.Psx, output, subdirs, !noDds, !noDds, UseFileStream: true);
            // Cancellation remains at the original per-file boundary; the legacy reader is synchronous.
            var result = TextureExtractionOperations.Execute(request, CancellationToken.None);

            totalTextures += result.TotalTextures;
            totalWritten += result.TexturesWritten;

            // ErrorMessage always makes the extraction unsuccessful. Invalid input can
            // still be Error+Skipped, while a non-skipped failure with no message is an
            // incomplete extraction and must also count as an error.
            var failed = result.ErrorMessage is not null
                         || result is { Skipped: false, Success: false };
            if (failed)
            {
                errors++;
            }

            if (verbose)
            {
                string status;
                if (result.ErrorMessage is { } errorMessage)
                {
                    status = CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Psx.Error", Markup.Escape(errorMessage));
                }
                else if (result.Skipped)
                {
                    status = CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Psx.Skipped");
                }
                else if (result.Success)
                {
                    status = CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Psx.Textures", result.TexturesWritten);
                }
                else
                {
                    status = CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.Psx.ErrorExtractedTextures",
                        result.TexturesWritten,
                        result.TotalTextures);
                }

                AnsiConsole.MarkupLine($"  {Markup.Escape(filename)}: {status}");
            }
        }

        stopwatch.Stop();
        var summary = CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Psx.ExtractedTexturesFromFilesInS",
            totalWritten,
            totalTextures,
            psxFiles.Length,
            stopwatch.Elapsed.TotalSeconds);
        if (errors > 0)
        {
            summary += CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Psx.Errors", errors);
        }

        AnsiConsole.MarkupLine(summary);

        return errors == 0 ? 0 : 1;
    }
}
