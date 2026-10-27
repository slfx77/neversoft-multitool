using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class TrgCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.TrgCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.TrgCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.TrgCommand.Create.verboseOption.Help")
        };

        var command = new Command("trg", CliHelp.Get("CLI.Help.TrgCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);

            return Task.FromResult(ExecuteCore(input, output, verbose, catalog, cancellationToken));
        });

        return command;
    }

    /// <summary>Exports the existing planned TRG inputs through the registered script exporter.</summary>
    /// <param name="input">The original file or directory selection.</param>
    /// <param name="output">The original destination root used by the collision-aware planner.</param>
    /// <param name="verbose">Whether to report the existing node counts, versions and type summary.</param>
    /// <param name="cancellationToken">The unchanged command token forwarded to each item.</param>
    /// <returns>The existing zero/single-failure exit convention and per-file accounting.</returns>
    /// <exception cref="OperationCanceledException">The command is canceled; already published outputs remain.</exception>
    /// <remarks>The registry does not acquire or retire sources. Existing enumeration, output planning,
    /// synchronous CLI execution and recoverable item reporting remain with this command.</remarks>
    internal static int Execute(
        string input,
        string output,
        bool verbose,
        CancellationToken cancellationToken)
        => ExecuteCore(input, output, verbose, CliHelp.Catalog, cancellationToken);

    /// <summary>Retains the invocation's catalog without translating script data or exported JSON.</summary>
    private static int ExecuteCore(string input, string output, bool verbose, IStringCatalog catalog,
        CancellationToken cancellationToken)
    {
        string Format(string key, params object?[] values)
        {
            var text = string.Format(CultureInfo.CurrentCulture, catalog.GetString(key), values);
            // Pseudo-localization adds literal outer brackets; escape those while retaining resource markup.
            return catalog is StringCatalog { PseudoLocalize: true } ? "[" + text + "]" : text;
        }

        if (!File.Exists(input) && !Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(Format("CLI.Script.PathNotFound", Markup.Escape(input)));
            return 1;
        }

        var files = GetTrgFiles(input);
        if (files.Length == 0)
        {
            AnsiConsole.MarkupLine(Format("CLI.Script.NoFiles", "TRG"));
            return 0;
        }

        var outputPaths = PlanOutputPaths(input, files, output);
        Directory.CreateDirectory(output);
        AnsiConsole.MarkupLine(Format("CLI.Script.Found", files.Length, "TRG"));

        var stopwatch = Stopwatch.StartNew();
        var totalParsed = 0;
        var totalNodes = 0;
        var errors = 0;
        var operations = ApplicationOperations.Create();

        for (var fileIndex = 0; fileIndex < files.Length; fileIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[fileIndex];
            var filename = Path.GetFileName(file);

            var result = operations.ExecuteAsync<ScriptExportRequest, ScriptExportOutcome>(
                    ScriptExportOperations.ExportId, new ScriptExportRequest(
                    new FileSystemAssetSource(file), ScriptAssetKind.Trg, outputPaths[fileIndex],
                    IncludeVerboseStatistics: verbose), cancellationToken)
                .GetAwaiter().GetResult();

            if (result.Success)
            {
                totalParsed++;
                totalNodes += result.NodeCount;

                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        Format("CLI.Script.TrgFile", Markup.Escape(filename), result.NodeCount,
                            result.VersionMajor, result.VersionMinor, Markup.Escape(result.NodeTypeSummary ?? string.Empty)));
                }
            }
            else
            {
                errors++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        $"  {Markup.Escape(filename)}: [red]{Markup.Escape(result.ErrorMessage ?? string.Empty)}[/]");
                }
            }
        }

        stopwatch.Stop();
        var summary = Format("CLI.Script.TrgSummary", totalParsed, files.Length, totalNodes,
            stopwatch.Elapsed.TotalSeconds);
        if (errors > 0)
        {
            summary += Format("CLI.Script.ErrorSummary", errors);
        }

        AnsiConsole.MarkupLine(summary);

        return errors > 0 ? 1 : 0;
    }

    private static string[] GetTrgFiles(string input)
    {
        if (File.Exists(input) && IsTrgFile(input))
        {
            return [input];
        }

        if (Directory.Exists(input))
        {
            return Directory.GetFiles(input, "*", SearchOption.AllDirectories)
                .Where(IsTrgFile)
                .ToArray();
        }

        return [];
    }

    private static bool IsTrgFile(string path)
    {
        var filename = Path.GetFileName(path);
        return filename.EndsWith(".trg", StringComparison.OrdinalIgnoreCase) ||
               filename.Contains(".trg.", StringComparison.OrdinalIgnoreCase);
    }

    private static string[] PlanOutputPaths(
        string inputRoot,
        string[] files,
        string outputRoot)
    {
        var inputIsDirectory = Directory.Exists(inputRoot);
        var candidates = files
            .Select((file, index) =>
            {
                var relativePath = inputIsDirectory
                    ? Path.GetRelativePath(inputRoot, file)
                    : Path.GetFileName(file);
                return new OutputCandidate(
                    index,
                    file,
                    Path.GetDirectoryName(relativePath) ?? "");
            })
            .ToArray();

        var paths = new string[files.Length];
        foreach (var directoryGroup in candidates.GroupBy(
                     static candidate => candidate.RelativeDirectory,
                     StringComparer.Ordinal))
        {
            var group = directoryGroup.ToArray();
            var outputNames = ScriptOutputPathPlanner.Plan(group
                .Select(static candidate => new ScriptOutputPathInput(
                    candidate.SourcePath,
                    ScriptOutputKind.Trg))
                .ToArray());

            for (var index = 0; index < group.Length; index++)
            {
                var candidate = group[index];
                paths[candidate.OriginalIndex] = string.IsNullOrEmpty(candidate.RelativeDirectory)
                    ? Path.Combine(outputRoot, outputNames[index])
                    : Path.Combine(outputRoot, candidate.RelativeDirectory, outputNames[index]);
            }
        }

        return paths;
    }

    private readonly record struct OutputCandidate(
        int OriginalIndex,
        string SourcePath,
        string RelativeDirectory);
}
