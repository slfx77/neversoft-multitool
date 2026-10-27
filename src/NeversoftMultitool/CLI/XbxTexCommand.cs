using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class XbxTexCommand
{
    private static readonly string[] SupportedSuffixes =
    [
        ".tex.xbx", ".img.xbx", ".tex.wpc", ".img.wpc",
        ".tex.stex.ngc", ".stex.ngc", ".tex.ngc", ".img.ngc", ".img.xen", ".img.ps3", ".stex", ".tex", ".img",
        // Next-gen FACECAA7 dictionaries (THAW/P8/PG on Xbox 360 and PS3).
        ".tex.xen", ".stex.xen", ".tex.ps3", ".stex.ps3", ".tex.dat",
        // Aspyr THPS4 PC drops the separator: alctex.dat.
        Thps4PcDatTextureFile.Suffix
    ];

    /// <summary>Creates the existing Xbox texture command with unchanged arguments, options and defaults.</summary>
    /// <returns>The command bound to synchronous batch execution.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description =
                CliHelp.Get("CLI.Help.XbxTexCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.XbxTexCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.XbxTexCommand.Create.verboseOption.Help")
        };

        var command = new Command("xbxtex", CliHelp.Get("CLI.Help.XbxTexCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);

            return Task.FromResult(Execute(input, output, verbose, cancellationToken));
        });

        return command;
    }

    /// <summary>Discovers and plans Xbox-family inputs, executing each through the portable texture operation.</summary>
    /// <param name="input">An existing input file or recursively searched directory.</param>
    /// <param name="output">The root directory for PNG outputs.</param>
    /// <param name="verbose">Whether to print existing per-file diagnostics and conversion counts.</param>
    /// <param name="cancellationToken">Cancels between files, preserving the established command boundary.</param>
    /// <returns>Zero for an empty or wholly successful batch; one for missing input or reported item failures.</returns>
    /// <exception cref="OperationCanceledException">Cancellation is requested before processing an item.</exception>
    /// <remarks>Unhandled reader and output failures propagate as before; successful outputs are retained.</remarks>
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
                .Where(IsXbxTextureFile)
                .ToList();
        }
        else
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.XbxTex.ErrorPathNotFound", Markup.Escape(input)));
            return 1;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.XbxTex.NoXboxTEXIMGFilesFound"));
            return 0;
        }

        Directory.CreateDirectory(output);
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.XbxTex.ProcessingXboxTEXIMGFileS", files.Count));

        var stopwatch = Stopwatch.StartNew();
        var converted = 0;
        var failed = 0;
        var totalTextures = 0;

        // Directory.GetFiles preserves the caller's relative/absolute path form.
        // Keep the root in that same form so mirrored collision paths are truly
        // relative even when the command was invoked with a relative directory.
        var inputRoot = Directory.Exists(input) ? input : null;
        var outputPlan = MeshOutputPathPlanner.Plan(files, GetOutputStem, inputRoot);

        foreach (var planned in outputPlan)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = planned.File;
            var filename = Path.GetFileName(file);
            var plannedOutput = string.IsNullOrEmpty(planned.Subdirectory)
                ? output
                : Path.Combine(output, planned.Subdirectory);

            var request = new TextureExtractionRequest(new FileSystemAssetSource(file), filename, filename,
                TextureFileFormat.XbxTextureFamily, plannedOutput, false, false, false, OutputStem: planned.Stem);
            // Preserve the existing per-file cancellation boundary and the planner's exact collision-safe stem.
            var result = TextureExtractionOperations.Execute(request, CancellationToken.None);
            if (!result.Success)
            {
                failed++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        $"  {Markup.Escape(filename)}: " +
                        $"[red]{Markup.Escape(result.ErrorMessage ?? CliHelp.Format(CliHelp.Catalog,
                            "CLI.Console.XbxTex.UnknownError"))}[/]");
                }

                continue;
            }

            var count = result.TexturesWritten;
            totalTextures += count;
            converted++;
            if (verbose)
            {
                var detail = TextureSourceDecoding.IsXbxFamilyImage(filename) ? CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.XbxTex.1TexturePNG",
                    count) : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.XbxTex.TexturesPNGs", result.TotalTextures, count);
                AnsiConsole.MarkupLine($"  {Markup.Escape(filename)}: [green]{detail}[/]");
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.XbxTex.ConvertedFilesTexturesFailedInS",
            converted,
            files.Count,
            totalTextures,
            failed,
            stopwatch.Elapsed.TotalSeconds));

        return failed == 0 ? 0 : 1;
    }

    /// <summary>Returns the family's established name before planning collision-safe relative destinations.</summary>
    /// <param name="file">The original physical input path.</param>
    /// <returns>The original Aspyr or compound-extension output stem.</returns>
    private static string GetOutputStem(string file)
    {
        return TextureSourceDecoding.GetXbxFamilyOutputStem(Path.GetFileName(file));
    }

    /// <summary>Recognizes the established directory-discovery suffixes without probing file contents.</summary>
    /// <param name="path">The enumerated physical input path.</param>
    /// <returns>Whether the original Xbox-family command accepts the filename.</returns>
    private static bool IsXbxTextureFile(string path)
    {
        var name = Path.GetFileName(path);
        return Thps4PcDatImageFile.IsCandidateFileName(name)
               || OrdinalFileName.HasAnySuffix(name, SupportedSuffixes);
    }
}
