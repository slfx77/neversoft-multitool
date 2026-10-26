using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class StrCommand
{
    /// <summary>The ordered process/input owner whose explicit STR command retirement did not finish.</summary>
    internal const string PendingRetirementDataKey = "StrCommand.PendingRetirement";

    /// <summary>Independent STR command cleanup failures retained without replacing the original operation error.</summary>
    internal const string RetirementCleanupDataKey = "StrCommand.RetirementCleanupFailure";

    /// <summary>Creates the existing STR command with command-scoped retention of unfinished input owners.</summary>
    /// <returns>The unchanged options and invocation behavior, with pending cleanup retried before new input.</returns>
    public static Command Create() => Create(null);

    /// <summary>Creates the same command with the existing converter seam for deterministic retirement checks.</summary>
    /// <param name="convertOverride">The original synchronous converter or null for production STR conversion.</param>
    /// <returns>A command whose own failed inputs remain reachable across exception normalization.</returns>
    internal static Command Create(Func<string, string, CancellationToken, SfdConvertResult>? convertOverride)
    {
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.StrCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.StrCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.StrCommand.Create.verboseOption.Help")
        };

        var command = new Command("str", CliHelp.Get("CLI.Help.StrCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);

        var retirement = new VideoCommandRetirement(PendingRetirementDataKey);
        command.SetAction((parseResult, cancellationToken) => retirement.InvokeAsync(() =>
        {
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);
            return Execute(input, output, verbose, convertOverride, cancellationToken);
        }, cancellationToken));

        return command;
    }

    /// <summary>Preserves STR batch selection, reporting and exits while retiring marked failures before propagation.</summary>
    /// <param name="input">The original top-level source directory.</param>
    /// <param name="output">The caller-selected output directory.</param>
    /// <param name="verbose">Enables the existing probe and per-item messages.</param>
    /// <param name="convertOverride">The existing synchronous converter seam or null for production conversion.</param>
    /// <param name="cancellationToken">The original admission, conversion and reporting token.</param>
    /// <returns>The unchanged empty/success/failure exit convention.</returns>
    /// <remarks>Only already-owned failed prerequisites are retired. Original files stay borrowed and a marked
    /// failure stops later input admission, preserving its exact exception and token.</remarks>
    internal static int Execute(
        string input,
        string output,
        bool verbose,
        Func<string, string, CancellationToken, SfdConvertResult>? convertOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] Directory not found: {Markup.Escape(input)}");
            return 1;
        }

        var strFiles = SelectCandidatePaths(
                Directory.GetFiles(input, "*", SearchOption.TopDirectoryOnly))
            .Where(IsCandidate)
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();

        if (strFiles.Length == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No .str files found in the specified directory.[/]");
            return 0;
        }

        var duplicateOutputStems = FindDuplicateOutputStems(strFiles);
        cancellationToken.ThrowIfCancellationRequested();
        if (duplicateOutputStems.Length > 0)
        {
            foreach (var stem in duplicateOutputStems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] Multiple STR inputs map to output stem " +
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

        var converter = convertOverride ?? ConvertWithFfmpeg;

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        cancellationToken.ThrowIfCancellationRequested();
        AnsiConsole.MarkupLine($"Found [green]{strFiles.Length}[/] STR file(s)");

        var stopwatch = Stopwatch.StartNew();
        var totalConverted = 0;
        var totalFailed = 0;

        var registry = VideoConversionOperations.Create((file, destination, token) =>
        {
            var filename = Markup.Escape(Path.GetFileName(file));

            if (verbose)
            {
                var probe = convertOverride == null ? StrConverter.Probe(file) : null;
                token.ThrowIfCancellationRequested();
                var probeInfo = string.Empty;
                if (probe != null)
                {
                    var audioInfo = probe.HasAudio ? ", audio" : string.Empty;
                    probeInfo = $": {probe.ResolutionDisplay}, {probe.FrameCount} frames, " +
                                $"{probe.DurationDisplay}{audioInfo}";
                }

                AnsiConsole.MarkupLine($"  {filename}{Markup.Escape(probeInfo)}");
            }

            return converter(file, destination, token);
        });
        var request = new SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>(
            strFiles.Select(file => new VideoConversionRequest(new FileSystemAssetSource(file),
                Path.GetFileName(file), Path.GetFileName(file), output)),
            completed: completed =>
        {
            var result = completed.Result;
            if (result.Success)
            {
                totalConverted++;
                if (result.BlackFramesSubstituted > 0)
                {
                    // Say it even without --verbose: the substitution is
                    // invisible in the output file, which just looks black.
                    AnsiConsole.MarkupLine(
                        $"    [yellow]{result.BlackFramesSubstituted}[/] frames failed to decode " +
                        "and were written black");
                }
                else if (verbose)
                {
                    AnsiConsole.MarkupLine("    → [green]OK[/]");
                }
            }
            else
            {
                totalFailed++;
                if (verbose)
                {
                    var error = result.ErrorMessage ?? "Conversion failed";
                    AnsiConsole.MarkupLine($"    → [red]{Markup.Escape(error)}[/]");
                }
            }
        });
        VideoCommandRetirement.Execute(() => registry.ExecuteAsync<SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>,
            IReadOnlyList<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>>(
            VideoConversionOperations.BatchId, request, cancellationToken).GetAwaiter().GetResult(),
            PendingRetirementDataKey, RetirementCleanupDataKey);

        cancellationToken.ThrowIfCancellationRequested();
        stopwatch.Stop();
        var failureInfo = totalFailed > 0 ? $", [red]{totalFailed} failed[/]" : "";
        AnsiConsole.MarkupLine(
            $"Converted [green]{totalConverted}[/]/{strFiles.Length} files{failureInfo} " +
            $"in {stopwatch.Elapsed.TotalSeconds:F2}s");

        cancellationToken.ThrowIfCancellationRequested();
        return totalFailed > 0 ? 1 : 0;

        bool IsCandidate(string file)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Quick check: skip files that aren't valid STR candidates (e.g. AFS archives).
            try
            {
                Span<byte> header = stackalloc byte[16];
                using var stream = File.OpenRead(file);
                if (stream.Read(header) < header.Length)
                {
                    return false;
                }

                return !(header[0] == 'A' && header[1] == 'F' &&
                         header[2] == 'S' && header[3] == 0);
            }
            catch
            {
                return false;
            }
        }
    }

    internal static string[] SelectCandidatePaths(IEnumerable<string> paths)
    {
        return paths
            .Where(static path =>
                Path.GetExtension(path).Equals(".str", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    internal static string[] FindDuplicateOutputStems(IEnumerable<string> paths)
    {
        return paths
            .GroupBy(
                static path => Path.GetFileNameWithoutExtension(path),
                StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .OrderBy(static stem => stem, StringComparer.Ordinal)
            .ToArray();
    }

    private static SfdConvertResult ConvertWithFfmpeg(
        string file,
        string destination,
        CancellationToken cancellationToken)
    {
        return StrConverter.ConvertToMp4(
            file,
            destination,
            cancellationToken: cancellationToken);
    }
}
