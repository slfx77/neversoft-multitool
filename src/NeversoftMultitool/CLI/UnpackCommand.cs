using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class UnpackCommand
{
    public static Command Create()
    {
        var inputArgument = new Argument<string>("input")
        {
            Description = "Root directory to scan for archives"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = "Enable verbose output"
        };

        var command = new Command("unpack",
            "Recursively extract all archives in-place (WAD/PRE/PRX/PRD/PRF/PKR/DDX/BON/PAK)");
        command.Arguments.Add(inputArgument);
        command.Options.Add(verboseOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(verboseOption),
                cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        bool verbose,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] Directory not found: {Markup.Escape(input)}");
            return 1;
        }

        var stopwatch = Stopwatch.StartNew();

        // Initial scan
        var initial = RecursiveUnpacker.Scan(input);
        var pending = initial.Count(a => !a.AlreadyExtracted);
        var skipped = initial.Count(a => a.AlreadyExtracted);
        AnsiConsole.MarkupLine(
            $"Found [green]{initial.Count}[/] archives " +
            $"([green]{pending}[/] to extract, [grey]{skipped}[/] already done)");

        if (pending == 0)
        {
            AnsiConsole.MarkupLine("[grey]Nothing to extract.[/]");
            return 0;
        }

        try
        {
            var results = RecursiveUnpacker.ExtractAll(
                input,
                archive =>
                {
                    if (verbose)
                    {
                        var rel = Path.GetRelativePath(input, archive.FilePath);
                        AnsiConsole.MarkupLine(
                            $"  [blue]{archive.ArchiveType}[/] {Markup.Escape(rel)}");
                    }
                },
                archive =>
                {
                    if (verbose && archive.Error != null)
                    {
                        AnsiConsole.MarkupLine($"    [red]Error:[/] {Markup.Escape(archive.Error)}");
                    }
                },
                (pass, newArchives) =>
                {
                    AnsiConsole.MarkupLine(
                        $"Pass {pass}: [green]{newArchives.Count}[/] archives to extract");
                },
                cancellationToken);

            stopwatch.Stop();
            var extracted = results.Count(a => a.Extracted);
            var errors = results.Count(a => a.Error != null);
            AnsiConsole.MarkupLine(
                $"Extracted [green]{extracted}[/] archives " +
                (errors > 0 ? $"([red]{errors}[/] errors) " : "") +
                $"in {stopwatch.Elapsed.TotalSeconds:F2}s");

            return errors == 0 ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
            return 1;
        }
    }
}
