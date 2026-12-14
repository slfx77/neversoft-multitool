using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using NeversoftMultitool.Core;
using Slfx77.Multitool.Core.Localization;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class UnpackCommand
{
    /// <summary>Creates the recursive extraction command with a retained presentation catalog.</summary>
    /// <returns>The existing command with unchanged arguments, ownership and extraction policy.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.UnpackCommand.Create.inputArgument.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.UnpackCommand.Create.verboseOption.Help")
        };
        var scanOption = new Option<bool>("--scan")
        {
            Description = CliHelp.Get("CLI.Help.UnpackCommand.Create.scanOption.Help")
        };
        var jsonOption = new Option<bool>("--json")
        {
            Description = CliHelp.Get("CLI.Help.UnpackCommand.Create.jsonOption.Help")
        };

        var command = new Command("unpack",
            CliHelp.Get("CLI.Help.UnpackCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(verboseOption);
        command.Options.Add(scanOption);
        command.Options.Add(jsonOption);

        var retirement = new RecursiveUnpackRetirement();
        var executionGate = new Lock();
        command.SetAction((parseResult, cancellationToken) =>
        {
            var scan = parseResult.GetValue(scanOption);
            var json = parseResult.GetValue(jsonOption);
            if (scan || json)
            {
                return ScanAsync(parseResult, parseResult.GetValue(inputArgument)!, scan, json, catalog, cancellationToken);
            }

            lock (executionGate)
            {
                return Task.FromResult(ExecuteCore(parseResult.GetValue(inputArgument)!,
                    parseResult.GetValue(verboseOption), retirement, null, catalog, cancellationToken));
            }
        });

        return command;
    }

    // A dry run: lists what the scan finds and writes nothing, so it needs neither the execution gate nor cleanup.
    private static async Task<int> ScanAsync(ParseResult parseResult, string input, bool scan, bool json,
        IStringCatalog catalog, CancellationToken cancellationToken)
    {
        using var localization = CliHelp.Use(catalog);
        var error = parseResult.InvocationConfiguration.Error;
        if (!scan)
        {
            await error.WriteLineAsync(CliHelp.Get("CLI.Unpack.JsonNeedsScan")).ConfigureAwait(false);
            return 1;
        }

        return await UnpackScanListing.WriteAsync(input, json,
            parseResult.InvocationConfiguration.Output, error, cancellationToken).ConfigureAwait(false);
    }

    internal static int Execute(
        string input,
        bool verbose,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteCore(input, verbose, null, null, CliHelp.Catalog, cancellationToken);
    }

    /// <summary>Retains failed cleanup on this command instance until the next explicit invocation retries it.</summary>
    /// <param name="input">The original recursive input directory.</param>
    /// <param name="verbose">The unchanged per-archive output option.</param>
    /// <param name="retirement">The command-owned boundary, serialized across invocations.</param>
    /// <param name="cancellationToken">The original processing token; cleanup retries are uncanceled.</param>
    /// <param name="extractArchive">Optional synchronous archive adapter for the same recursive dispatcher.</param>
    /// <returns>The original zero/success or one/error-or-cancellation exit code.</returns>
    internal static int ExecuteOwned(string input, bool verbose, RecursiveUnpackRetirement retirement,
        CancellationToken cancellationToken, Action<string, CancellationToken>? extractArchive = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteCore(input, verbose, retirement, extractArchive, CliHelp.Catalog, cancellationToken);
    }

    /// <summary>Executes one serialized invocation without discarding marked archive exceptions.</summary>
    /// <param name="input">The captured directory.</param><param name="verbose">The original diagnostic option.</param>
    /// <param name="retirement">A persistent command owner, or null for compatibility callers that receive marked failures.</param>
    /// <param name="cancellationToken">The processing token.</param>
    /// <param name="extractArchive">The optional original-dispatch substitute.</param>
    /// <param name="catalog">The presentation catalog captured for this invocation.</param>
    /// <returns>The original command exit code, with unfinished cleanup always reported as failure.</returns>
    private static int ExecuteCore(string input, bool verbose, RecursiveUnpackRetirement? retirement,
        Action<string, CancellationToken>? extractArchive, IStringCatalog catalog, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (retirement is not null)
        {
            try { RetireAsync(retirement).GetAwaiter().GetResult(); }
            catch (Exception error)
            {
                WriteMessage(catalog, "CLI.Unpack.CleanupFailed", Markup.Escape(error.Message));
                return 1;
            }
        }

        if (!Directory.Exists(input))
        {
            WriteMessage(catalog, "CLI.Unpack.DirectoryNotFound", Markup.Escape(input));
            return 1;
        }

        var stopwatch = Stopwatch.StartNew();

        // Initial scan
        var initial = RecursiveUnpacker.Scan(input);
        var pending = initial.Count(a => !a.AlreadyExtracted);
        var skipped = initial.Count(a => a.AlreadyExtracted);
        WriteMessage(catalog, "CLI.Unpack.Found", initial.Count, pending, skipped);

        if (pending == 0)
        {
            WriteMessage(catalog, "CLI.Unpack.NothingToExtract");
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
                        WriteMessage(catalog, "CLI.Unpack.ArchiveError", Markup.Escape(archive.Error));
                    }
                },
                (pass, newArchives) =>
                {
                    WriteMessage(catalog, "CLI.Unpack.Pass", pass, newArchives.Count);
                },
                retirement, cancellationToken, extractArchive);

            stopwatch.Stop();
            var extracted = results.Count(a => a.Extracted);
            var errors = results.Count(a => a.Error != null);
            WriteMessage(catalog, errors > 0 ? "CLI.Unpack.CompletedWithErrors" : "CLI.Unpack.Completed",
                extracted, stopwatch.Elapsed.TotalSeconds, errors);

            return errors == 0 ? 0 : 1;
        }
        catch (OperationCanceledException error) when (retirement is not null || RecursiveUnpackRetirement.GetPending(error) is null)
        {
            WriteMessage(catalog, "CLI.Unpack.Cancelled");
            if (retirement?.HasPending == true)
            {
                WriteMessage(catalog, "CLI.Unpack.CleanupPending");
            }
            return 1;
        }
        catch (Exception error) when (retirement?.HasPending == true)
        {
            WriteMessage(catalog, "CLI.Unpack.Error", Markup.Escape(error.Message));
            WriteMessage(catalog, "CLI.Unpack.CleanupPending");
            return 1;
        }
    }

    /// <summary>Formats complete authored status messages without interpreting source diagnostics as templates.</summary>
    /// <param name="catalog">The retained application catalog for display wording.</param>
    /// <param name="key">The resource key for the complete Spectre markup template.</param>
    /// <param name="arguments">Original counts, durations and already markup-escaped paths or diagnostics.</param>
    private static void WriteMessage(IStringCatalog catalog, string key, params object?[] arguments)
    {
        var text = string.Format(CultureInfo.CurrentCulture, catalog.GetString(key), arguments);
        // Escape the pseudo-localization wrapper while preserving the resource's authored Spectre markup.
        AnsiConsole.MarkupLine(catalog is StringCatalog { PseudoLocalize: true } ? "[" + text + "]" : text);
    }

    /// <summary>Awaits a fresh cleanup attempt without blocking its worker-scheduled retirement context.</summary>
    /// <param name="retirement">The same command owner used by the preceding failed invocation.</param>
    /// <returns>Actual completion or the unchanged cleanup exception.</returns>
    private static async Task RetireAsync(RecursiveUnpackRetirement retirement)
        => await retirement.DisposeAsync().ConfigureAwait(false);
}
