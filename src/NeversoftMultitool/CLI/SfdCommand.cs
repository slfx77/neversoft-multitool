using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Video;
using Spectre.Console;
using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Localization;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.CLI;

public static class SfdCommand
{
    /// <summary>The ordered process/input owner whose explicit CLI retirement retry did not finish.</summary>
    internal const string PendingRetirementDataKey = "SfdCommand.PendingRetirement";

    /// <summary>Independent CLI retirement failures attached without replacing the original operation error.</summary>
    internal const string RetirementCleanupDataKey = "SfdCommand.RetirementCleanupFailure";

    /// <summary>Creates the existing video command with command-scoped retention of unfinished process inputs.</summary>
    /// <returns>The unchanged CLI contract, retrying retained cleanup before another invocation can admit input.</returns>
    public static Command Create() => Create(null, null);

    /// <summary>Creates the same command with deterministic converter and verbose-probe adapters for ownership checks.</summary>
    /// <param name="convertOverride">The existing synchronous converter seam; null uses production conversion.</param>
    /// <param name="probeOverride">Optional verbose metadata callback; null preserves the original probe policy.</param>
    /// <returns>A command retaining only its own unfinished input owners across invocation error reporting.</returns>
    internal static Command Create(Func<string, string, CancellationToken, SfdConvertResult>? convertOverride,
        Func<string, CancellationToken, SfdProbeResult?>? probeOverride)
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.SfdCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.SfdCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.SfdCommand.Create.verboseOption.Help")
        };

        var entryOption = new Option<string?>("--entry")
        {
            Description = CliHelp.Get("CLI.Help.SfdCommand.Create.entryOption.Help")
        };

        var command = new Command("sfd",
            CliHelp.Get("CLI.Help.SfdCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.Options.Add(entryOption);

        var retirement = new VideoCommandRetirement(PendingRetirementDataKey);
        command.SetAction((parseResult, cancellationToken) => retirement.InvokeAsync(() =>
        {
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);
            return ExecuteCore(input, output, verbose, convertOverride, probeOverride, catalog,
                parseResult.GetValue(entryOption), cancellationToken);
        }, cancellationToken));

        return command;
    }

    /// <summary>Preserves SFD command preflights and reporting while executing the shared sequential job.</summary>
    /// <param name="input">The top-level input directory.</param>
    /// <param name="output">The existing output-directory option.</param>
    /// <param name="verbose">Enables unchanged per-file probe or failure messages.</param>
    /// <param name="convertOverride">The existing synchronous test seam, bypassing executable discovery.</param>
    /// <param name="cancellationToken">Cancels preflight, conversion and reporting with its original identity.</param>
    /// <returns>Zero for empty or successful input, one for preflight or per-item failures.</returns>
    /// <exception cref="OperationCanceledException">The command was canceled; prior outputs are retained.</exception>
    internal static int Execute(
        string input,
        string output,
        bool verbose,
        Func<string, string, CancellationToken, SfdConvertResult>? convertOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteCore(input, output, verbose, convertOverride, null, CliHelp.Catalog, null, cancellationToken);
    }

    /// <summary>Preserves existing batch execution and includes verbose metadata callbacks inside the retirement boundary.</summary>
    /// <param name="input">The original top-level input directory.</param>
    /// <param name="output">The captured destination directory.</param>
    /// <param name="verbose">Enables the unchanged completed-item metadata reporting.</param>
    /// <param name="convertOverride">Optional existing converter seam.</param>
    /// <param name="probeOverride">Optional completed-item probe seam; no format or playback policy is changed.</param>
    /// <param name="catalog">The human-output catalog captured when this command was constructed.</param>
    /// <param name="entryPath">An exact Nintendo DS cartridge-relative Bink path, when selected.</param>
    /// <param name="cancellationToken">The exact invocation token checked before admission and after execution.</param>
    /// <returns>The original empty/success/failure exit convention.</returns>
    private static int ExecuteCore(string input, string output, bool verbose,
        Func<string, string, CancellationToken, SfdConvertResult>? convertOverride,
        Func<string, CancellationToken, SfdProbeResult?>? probeOverride, IStringCatalog catalog,
        string? entryPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (entryPath is not null || OrdinalFileName.HasExtension(input, ".nds") && File.Exists(input))
        {
            var cartridgeTimer = Stopwatch.StartNew();
            var batch = SfdDsBinkInput.Export(input, entryPath, output, convertOverride, catalog,
                ReportCartridgeMovie, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (batch.ErrorMessage is { } error)
            {
                WriteMessage("CLI.Video.Sfd.EntryFailed", Markup.Escape(error));
                return 1;
            }
            if (batch.Found == 0)
            {
                WriteMessage("CLI.Video.Sfd.CartridgeNoFiles");
                return 0;
            }

            var failures = batch.Found - batch.Converted;
            WriteMessage(failures == 0 ? "CLI.Video.ConvertedSummary" : "CLI.Video.ConvertedFailedSummary",
                batch.Converted, batch.Found, cartridgeTimer.Elapsed.TotalSeconds, failures);
            return failures == 0 ? 0 : 1;
        }

        if (!Directory.Exists(input))
        {
            WriteMessage("CLI.Video.DirectoryNotFound", Markup.Escape(input));
            return 1;
        }

        var sfdFiles = SelectCandidatePaths(
            Directory.GetFiles(input, "*", SearchOption.TopDirectoryOnly));
        cancellationToken.ThrowIfCancellationRequested();

        if (sfdFiles.Length == 0)
        {
            WriteMessage("CLI.Video.Sfd.NoFiles");
            return 0;
        }

        var duplicateStems = FindDuplicateOutputStems(sfdFiles);
        cancellationToken.ThrowIfCancellationRequested();
        if (duplicateStems.Length > 0)
        {
            foreach (var stem in duplicateStems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WriteMessage("CLI.Video.Sfd.DuplicateStem", Markup.Escape(stem));
            }

            return 1;
        }

        if (convertOverride == null)
        {
            var ffmpegPath = SfdConverter.FindFfmpeg(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (ffmpegPath == null)
            {
                WriteMessage("CLI.Video.FfmpegNotFound");
                return 1;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        cancellationToken.ThrowIfCancellationRequested();
        WriteMessage("CLI.Video.Sfd.Found", sfdFiles.Length);

        var stopwatch = Stopwatch.StartNew();
        var totalConverted = 0;
        var totalFailed = 0;

        var request = new SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>(
            sfdFiles.Select(file => new VideoConversionRequest(new FileSystemAssetSource(file),
                Path.GetFileName(file), Path.GetFileName(file), output)),
            completed: completed =>
        {
            var file = completed.Input.Source.FileSystemPath!;
            var filename = Markup.Escape(Path.GetFileName(file));
            var result = completed.Result;
            if (result.Success)
            {
                totalConverted++;
                if (verbose)
                {
                    SfdProbeResult? probe = null;
                    if (probeOverride is not null)
                    {
                        probe = probeOverride(file, cancellationToken);
                    }
                    else if (convertOverride is null)
                    {
                        probe = SfdConverter.Probe(file, cancellationToken);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    var info = probe != null
                        ? $"{probe.ResolutionDisplay}, {probe.DurationDisplay}"
                        : catalog.GetString("CLI.Video.Success");
                    AnsiConsole.MarkupLine(
                        $"  {filename}: [green]{Markup.Escape(info)}[/]");
                }
            }
            else
            {
                totalFailed++;
                if (verbose)
                {
                    var error = result.ErrorMessage ?? catalog.GetString("CLI.Video.ConversionFailed");
                    AnsiConsole.MarkupLine(
                        $"  {filename}: [red]{Markup.Escape(error)}[/]");
                }
            }
        });
        ExecuteWithInputRetirement(() => VideoConversionOperations.Create(convertOverride).ExecuteAsync<
            SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>,
            IReadOnlyList<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>>(
            VideoConversionOperations.BatchId, request, cancellationToken).GetAwaiter().GetResult());

        cancellationToken.ThrowIfCancellationRequested();
        stopwatch.Stop();
        WriteMessage(
            totalFailed > 0 ? "CLI.Video.ConvertedFailedSummary" : "CLI.Video.ConvertedSummary",
            totalConverted, sfdFiles.Length, stopwatch.Elapsed.TotalSeconds, totalFailed);

        cancellationToken.ThrowIfCancellationRequested();
        return totalFailed > 0 ? 1 : 0;

        void ReportCartridgeMovie(string path, SfdConvertResult result)
        {
            if (result.Success)
            {
                if (verbose)
                {
                    WriteMessage("CLI.Video.Sfd.EntryConverted", Markup.Escape(entryPath ?? path));
                }
            }
            else if (entryPath is not null || verbose)
            {
                WriteMessage("CLI.Video.Sfd.EntryFailed",
                    Markup.Escape(result.ErrorMessage ?? catalog.GetString("CLI.Video.ConversionFailed")));
            }
        }

        string FormatMessage(string key, params object?[] arguments) =>
            string.Format(CultureInfo.CurrentCulture, catalog.GetString(key), arguments);

        void WriteMessage(string key, params object?[] arguments)
        {
            var text = FormatMessage(key, arguments);
            // Escape the catalog's literal outer brackets while keeping authored markup active.
            if (catalog is StringCatalog { PseudoLocalize: true })
            {
                text = "[" + text + "]";
            }
            AnsiConsole.MarkupLine(text);
        }
    }

    /// <summary>Retries a marked conversion or reporting failure before preserving its original CLI error.</summary>
    /// <param name="operation">The original batch, including completed-item reporting callbacks.</param>
    /// <remarks>The shared application policy retains the existing SFD marker keys and exact failed owner.</remarks>
    internal static void ExecuteWithInputRetirement(Action operation)
        => VideoCommandRetirement.Execute(operation, PendingRetirementDataKey, RetirementCleanupDataKey);

    internal static string[] SelectCandidatePaths(IEnumerable<string> paths)
    {
        return paths
            .Where(static path => FfmpegVideoFormats.IsFfmpegVideo(path))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    internal static string[] FindDuplicateOutputStems(IEnumerable<string> paths)
    {
        return paths
            .GroupBy(
                // Must use the same compound-suffix rule the converter names its
                // output with, or foo.bik and foo.bik.xen produce two distinct
                // keys but one output file — a silent overwrite instead of the
                // duplicate-stem error this guard exists to raise. MP4 output
                // names are Windows/case-insensitive even when this CLI is run
                // from a case-sensitive host.
                static path => FfmpegVideoFormats.GetOutputStem(path),
                StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .OrderBy(static stem => stem, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static stem => stem, StringComparer.Ordinal)
            .ToArray();
    }

}
