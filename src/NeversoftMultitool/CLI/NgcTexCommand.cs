using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class NgcTexCommand
{
    private static readonly string[] SupportedSuffixes =
        [".tex.stex.ngc", ".stex.ngc", ".tex.ngc", ".img.ngc"];

    public static Command Create()
    {
        var inputArgument = new Argument<string>("input")
        {
            Description =
                CliHelp.Get("CLI.Help.NgcTexCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.NgcTexCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.NgcTexCommand.Create.verboseOption.Help")
        };

        var command = new Command("ngctex", CliHelp.Get("CLI.Help.NgcTexCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);

            return Task.FromResult(Execute(input, output, verbose, cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool verbose,
        CancellationToken cancellationToken = default)
    {
        List<string> files;

        if (File.Exists(input))
        {
            files = [input];
        }
        else if (Directory.Exists(input))
        {
            files = Directory.GetFiles(input, "*.*", SearchOption.AllDirectories)
                .Where(IsNgcTextureFile)
                .ToList();
        }
        else
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] Path not found: {Markup.Escape(input)}");
            return 1;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No GameCube texture files found.[/]");
            return 0;
        }

        var (supported, unsupported) = FormatProbe.PartitionFiles(files, FormatProbe.ProbeTexture);
        if (unsupported.Count > 0)
        {
            AnsiConsole.MarkupLine(
                $"Found [green]{files.Count}[/] files " +
                $"([green]{supported.Count}[/] supported, [yellow]{unsupported.Count}[/] unsupported)");
            foreach (var (fileName, reason) in unsupported)
            {
                AnsiConsole.MarkupLine($"  [yellow]\u26a0[/] {Markup.Escape(fileName)}: {Markup.Escape(reason)}");
            }
        }

        if (supported.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No supported GameCube texture files to process.[/]");
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        AnsiConsole.MarkupLine($"Processing [green]{supported.Count}[/] GameCube texture file(s)");

        // Directory.GetFiles preserves the caller's relative/absolute path form.
        // Keep the root in that same form so mirrored collision paths are truly
        // relative even when the command was invoked with a relative directory.
        var inputRoot = Directory.Exists(input) ? input : null;
        var outputPlan = MeshOutputPathPlanner.Plan(
            supported,
            static file => OrdinalFileName.StripCompoundSuffix(
                Path.GetFileName(file), SupportedSuffixes),
            inputRoot);

        var stopwatch = Stopwatch.StartNew();
        var converted = 0;
        var failed = 0;
        var totalTextures = 0;

        foreach (var planned in outputPlan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = planned.File;
            var fileName = Path.GetFileName(file);
            var plannedOutput = string.IsNullOrEmpty(planned.Subdirectory)
                ? output
                : Path.Combine(output, planned.Subdirectory);
            try
            {
                var request = new TextureExtractionRequest(new FileSystemAssetSource(file), fileName, fileName,
                    TextureFileFormat.NgcTex, plannedOutput, false, false, false, OutputStem: planned.Stem);
                // Preserve the existing per-file cancellation boundary and the planner's exact collision-safe stem.
                var result = TextureExtractionOperations.Execute(request, CancellationToken.None);
                if (!result.Success)
                {
                    failed++;
                    if (verbose)
                    {
                        AnsiConsole.MarkupLine(
                            $"  {Markup.Escape(fileName)}: " +
                            $"[red]{Markup.Escape(result.ErrorMessage ?? "Unknown error")}[/]");
                    }

                    continue;
                }

                var written = result.TexturesWritten;
                totalTextures += written;
                converted++;

                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        $"  {Markup.Escape(fileName)}: " +
                        $"[green]{result.TotalTextures} textures, {written} PNGs[/]");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        $"  {Markup.Escape(fileName)}: [red]{Markup.Escape(ex.Message)}[/]");
                }
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(
            $"Converted [green]{converted}[/]/{supported.Count} files " +
            $"({totalTextures:N0} textures, {failed} failed) " +
            $"in {stopwatch.Elapsed.TotalSeconds:F2}s");

        return failed == 0 ? 0 : 1;
    }

    private static bool IsNgcTextureFile(string path)
    {
        return FormatProbeTexture.IsNgcTextureFileName(Path.GetFileName(path));
    }
}
