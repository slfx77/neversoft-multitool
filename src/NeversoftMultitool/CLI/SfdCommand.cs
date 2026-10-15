using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats.Video;
using Spectre.Console;
using NeversoftMultitool.Core.Formats;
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
        var inputArgument = new Argument<string>("input")
        {
            Description = "Path to directory containing video files (.sfd, .pss, .bik, .bik.xen, .pmf, .tgr, .smo)"
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = "Output directory for converted MP4 files",
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = "Enable verbose output"
        };

        var command = new Command("sfd",
            "Convert video files to MP4 (SFD/BIK via ffmpeg, PSS with ADS audio extraction)");
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);

        // Embedded hosts may normalize invocation exceptions while retaining this exact command instance.
        var pendingRetirements = new ConcurrentDictionary<IAsyncDisposable, byte>(ReferenceEqualityComparer.Instance);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            await RetryPendingRetirementsAsync(pendingRetirements, cancellationToken).ConfigureAwait(false);
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);

            try
            {
                return ExecuteCore(input, output, verbose, convertOverride, probeOverride, cancellationToken);
            }
            catch (Exception failure)
            {
                if (failure.Data[PendingRetirementDataKey] is IAsyncDisposable retirement)
                {
                    pendingRetirements.TryAdd(retirement, 0);
                }
                throw;
            }
        });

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
        => ExecuteCore(input, output, verbose, convertOverride, null, cancellationToken);

    /// <summary>Preserves existing batch execution and includes verbose metadata callbacks inside the retirement boundary.</summary>
    /// <param name="input">The original top-level input directory.</param>
    /// <param name="output">The captured destination directory.</param>
    /// <param name="verbose">Enables the unchanged completed-item metadata reporting.</param>
    /// <param name="convertOverride">Optional existing converter seam.</param>
    /// <param name="probeOverride">Optional completed-item probe seam; no format or playback policy is changed.</param>
    /// <param name="cancellationToken">The exact invocation token checked before admission and after execution.</param>
    /// <returns>The original empty/success/failure exit convention.</returns>
    private static int ExecuteCore(string input, string output, bool verbose,
        Func<string, string, CancellationToken, SfdConvertResult>? convertOverride,
        Func<string, CancellationToken, SfdProbeResult?>? probeOverride, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] Directory not found: {Markup.Escape(input)}");
            return 1;
        }

        var sfdFiles = SelectCandidatePaths(
            Directory.GetFiles(input, "*", SearchOption.TopDirectoryOnly));
        cancellationToken.ThrowIfCancellationRequested();

        if (sfdFiles.Length == 0)
        {
            AnsiConsole.MarkupLine(
                "[yellow]No video files (.sfd, .pss, .bik, .bik.xen, .pmf, .tgr, .smo) found in the specified directory.[/]");
            return 0;
        }

        var duplicateStems = FindDuplicateOutputStems(sfdFiles);
        cancellationToken.ThrowIfCancellationRequested();
        if (duplicateStems.Length > 0)
        {
            foreach (var stem in duplicateStems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] Multiple video inputs map to output stem " +
                    $"[green]{Markup.Escape(stem)}[/]");
            }

            return 1;
        }

        if (convertOverride == null)
        {
            var ffmpegPath = SfdConverter.FindFfmpeg(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (ffmpegPath == null)
            {
                AnsiConsole.MarkupLine(
                    "[red]Error:[/] ffmpeg not found on PATH. " +
                    "Install ffmpeg ([link]https://ffmpeg.org[/]) and ensure it's accessible.");
                return 1;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        cancellationToken.ThrowIfCancellationRequested();
        AnsiConsole.MarkupLine($"Found [green]{sfdFiles.Length}[/] video file(s)");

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
                        : "OK";
                    AnsiConsole.MarkupLine(
                        $"  {filename}: [green]{Markup.Escape(info)}[/]");
                }
            }
            else
            {
                totalFailed++;
                if (verbose)
                {
                    var error = result.ErrorMessage ?? "Conversion failed";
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
        var failureInfo = totalFailed > 0 ? $", [red]{totalFailed} failed[/]" : "";
        AnsiConsole.MarkupLine(
            $"Converted [green]{totalConverted}[/]/{sfdFiles.Length} files{failureInfo} " +
            $"in {stopwatch.Elapsed.TotalSeconds:F2}s");

        cancellationToken.ThrowIfCancellationRequested();
        return totalFailed > 0 ? 1 : 0;
    }

    /// <summary>Retries a marked conversion or reporting failure's ordered inputs before CLI error reporting resumes.</summary>
    /// <param name="operation">The existing synchronous batch, including its completed-item reporting callbacks.</param>
    /// <exception cref="ArgumentNullException">The operation callback is null.</exception>
    /// <remarks>The same original error and cancellation token propagate after one retirement attempt. A failed
    /// retry remains reachable with independent cleanup diagnostics and stops the batch before another input is
    /// admitted. Only prerequisites already owned by the failure are retired; original files stay borrowed.</remarks>
    internal static void ExecuteWithInputRetirement(Action operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        try
        {
            operation();
        }
        catch (Exception failure)
        {
            if (VideoConversionOperation.GetRetirement(failure) is { } retirement)
            {
                try
                {
                    retirement.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception cleanupFailure)
                {
                    failure.Data[PendingRetirementDataKey] = retirement;
                    if (!ReferenceEquals(failure, cleanupFailure))
                    {
                        var previous = failure.Data[RetirementCleanupDataKey] as Exception;
                        failure.Data[RetirementCleanupDataKey] = previous is null
                            ? cleanupFailure
                            : new AggregateException(previous, cleanupFailure);
                    }
                }
            }
            throw;
        }
    }

    /// <summary>Retries only this command's retained failed owners before new invocation input is admitted.</summary>
    /// <param name="pending">The command-local owners kept across exception normalization.</param>
    /// <param name="cancellationToken">The next invocation's admission token; it does not cancel old owners.</param>
    /// <returns>Completion after every captured owner retires; failed owners remain reachable for later retry.</returns>
    /// <exception cref="OperationCanceledException">Admission is canceled before another retirement attempt.</exception>
    /// <remarks>Only successful cleanup removes an owner. New invocation source paths are not opened during retry.</remarks>
    private static async Task RetryPendingRetirementsAsync(ConcurrentDictionary<IAsyncDisposable, byte> pending,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var owner in pending.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await owner.DisposeAsync().ConfigureAwait(false);
            pending.TryRemove(owner, out _);
        }
    }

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
