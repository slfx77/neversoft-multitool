using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats.Wgt;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Inspection-only JSON export for supported source-proven compiled WGT metadata.</summary>
public static class WgtCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.WgtCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.WgtCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.WgtCommand.Create.verboseOption.Help")
        };

        var command = new Command(
            "wgt",
            CliHelp.Get("CLI.Help.WgtCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption)!,
                parseResult.GetValue(verboseOption),
                cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool verbose,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(input) && !Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Wgt.InputDoesNotExist", Markup.Escape(input)));
            return 1;
        }

        string[] files;
        try
        {
            files = FindFiles(input);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Wgt.FailedToEnumerateWGTInput", Markup.Escape(ex.Message)));
            return 1;
        }

        if (files.Length == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Wgt.NoSupportedWgtPs2OrWgt"));
            return 1;
        }

        var stopwatch = Stopwatch.StartNew();
        var parsed = 0;
        var errors = 0;
        long totalVertices = 0;

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!TryGetPlatform(file, out var platform))
                {
                    throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog, "CLI.Console.Wgt.UnsupportedWGTPlatformSuffix"));
                }

                var document = CutsceneWeightMapFile.Parse(File.ReadAllBytes(file), platform);
                var outputPath = GetOutputPath(input, file, output);
                CutsceneWeightMapJsonExporter.Write(outputPath, file, document);
                parsed++;
                totalVertices += document.Vertices.Length;

                if (verbose)
                {
                    var platformName = platform == CutsceneWeightMapPlatform.Ps2 ? "PS2" : "Xbox";
                    AnsiConsole.MarkupLine(
                        $"  [green]{Markup.Escape(Path.GetFileName(file))}[/]: " +
                        $"platform={platformName} version={document.Version} " +
                        $"vertices={document.Vertices.Length}");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors++;
                AnsiConsole.MarkupLine(
                    $"  [red]{Markup.Escape(Path.GetFileName(file))}: {Markup.Escape(ex.Message)}[/]");
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Wgt.ParsedWGTFilesMeshScalingVertices",
            parsed,
            files.Length,
            totalVertices,
            stopwatch.Elapsed.TotalSeconds,
            errors == 0 ? string.Empty : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Wgt.Errors", errors)));
        return errors == 0 ? 0 : 1;
    }

    private static string[] FindFiles(string input)
    {
        if (File.Exists(input))
        {
            return IsSupportedFile(input) ? [input] : [];
        }

        if (!Directory.Exists(input))
        {
            return [];
        }

        return Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories)
            .Where(IsSupportedFile)
            .OrderBy(static file => file, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static file => file, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsSupportedFile(string filePath)
    {
        return TryGetPlatform(filePath, out _);
    }

    internal static bool TryGetPlatform(string filePath, out CutsceneWeightMapPlatform platform)
    {
        if (filePath.EndsWith(".wgt.ps2", StringComparison.OrdinalIgnoreCase))
        {
            platform = CutsceneWeightMapPlatform.Ps2;
            return true;
        }

        if (filePath.EndsWith(".wgt.xbx", StringComparison.OrdinalIgnoreCase))
        {
            platform = CutsceneWeightMapPlatform.Xbox;
            return true;
        }

        platform = default;
        return false;
    }

    internal static string GetOutputPath(string inputRoot, string filePath, string outputRoot)
    {
        string relativePath;
        if (Directory.Exists(inputRoot))
        {
            relativePath = Path.GetRelativePath(
                Path.GetFullPath(inputRoot),
                Path.GetFullPath(filePath));
            if (Path.IsPathRooted(relativePath)
                || relativePath.Equals("..", StringComparison.Ordinal)
                || relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(CliHelp.Format(CliHelp.Catalog,
                    "CLI.Console.Wgt.WGTInputIsOutsideInputRoot",
                    filePath,
                    inputRoot));
            }
        }
        else
        {
            relativePath = Path.GetFileName(filePath);
        }

        var relativeDirectory = Path.GetDirectoryName(relativePath);
        var outputName = Path.GetFileName(relativePath) + ".json";
        var candidate = string.IsNullOrEmpty(relativeDirectory)
            ? Path.Combine(outputRoot, outputName)
            : Path.Combine(outputRoot, relativeDirectory, outputName);

        var outputRelative = Path.GetRelativePath(
            Path.GetFullPath(outputRoot),
            Path.GetFullPath(candidate));
        if (Path.IsPathRooted(outputRelative)
            || outputRelative.Equals("..", StringComparison.Ordinal)
            || outputRelative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || outputRelative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(CliHelp.Format(CliHelp.Catalog,
                "CLI.Console.Wgt.WGTOutputEscapesOutputRoot",
                candidate,
                outputRoot));
        }

        return candidate;
    }
}
