using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Core.Operations;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class VidCommand
{
    public static Command Create()
    {
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.VidCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.VidCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.VidCommand.Create.verboseOption.Help")
        };
        var framesOption = new Option<bool>("--frames")
        {
            Description = CliHelp.Get("CLI.Help.VidCommand.Create.framesOption.Help")
        };

        var command = new Command(
            "vid",
            CliHelp.Get("CLI.Help.VidCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.Options.Add(framesOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);
            var writeFrames = parseResult.GetValue(framesOption);

            return Task.FromResult(Execute(
                input,
                output,
                verbose,
                writeFrames,
                cancellationToken: cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool verbose,
        bool writeFrames,
        Func<string, Vid1VideoProbeResult?>? probeOverride = null,
        Func<string, string, bool, CancellationToken, SfdConvertResult>? convertOverride = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] Directory not found: {Markup.Escape(input)}");
            return 1;
        }

        var candidates = SelectCandidatePaths(
            Directory.GetFiles(input, "*", SearchOption.TopDirectoryOnly));
        cancellationToken.ThrowIfCancellationRequested();

        var probeFile = probeOverride ?? Vid1VideoConverter.Probe;
        var vidFiles = new List<(string File, Vid1VideoProbeResult Probe)>();
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var probe = probeFile(candidate);
            cancellationToken.ThrowIfCancellationRequested();
            if (probe != null)
            {
                vidFiles.Add((candidate, probe));
            }
        }

        if (vidFiles.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No valid .vid files found in the specified directory.[/]");
            return 0;
        }

        var duplicateOutputStems = FindDuplicateOutputStems(
            vidFiles.Select(static item => item.File));
        cancellationToken.ThrowIfCancellationRequested();
        if (duplicateOutputStems.Length > 0)
        {
            foreach (var stem in duplicateOutputStems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] Multiple VID inputs map to output stem " +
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
        AnsiConsole.MarkupLine($"Found [green]{vidFiles.Count}[/] VID1 file(s)");

        var stopwatch = Stopwatch.StartNew();
        var totalConverted = 0;
        var totalFailed = 0;

        var probes = vidFiles.ToDictionary(static item => item.File, static item => item.Probe, StringComparer.Ordinal);
        var registry = VideoConversionOperations.Create((file, destination, token) =>
        {
            var fileName = Markup.Escape(Path.GetFileName(file));

            if (verbose)
            {
                var probe = probes[file];
                var audioInfo = probe.HasAudio
                    ? $", {probe.AudioSampleRate} Hz, {probe.AudioChannels} ch"
                    : string.Empty;
                var probeInfo = $"{probe.ResolutionDisplay}, {probe.DurationDisplay}, " +
                                $"{probe.VariantDisplay}{audioInfo}";
                AnsiConsole.MarkupLine($"  {fileName}: {Markup.Escape(probeInfo)}");
            }

            return converter(file, destination, writeFrames, token);
        });
        var request = new SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>(
            vidFiles.Select(item => new VideoConversionRequest(new FileSystemAssetSource(item.File),
                Path.GetFileName(item.File), Path.GetFileName(item.File), output)),
            completed: completed =>
        {
            var result = completed.Result;
            if (result.Success)
            {
                totalConverted++;
                if (verbose)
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
        registry.ExecuteAsync<SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>,
            IReadOnlyList<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>>(
            VideoConversionOperations.BatchId, request, cancellationToken).GetAwaiter().GetResult();

        cancellationToken.ThrowIfCancellationRequested();
        stopwatch.Stop();
        var failureInfo = totalFailed > 0 ? $", [red]{totalFailed} failed[/]" : "";
        AnsiConsole.MarkupLine(
            $"{(writeFrames ? "Exported frames from" : "Converted")} " +
            $"[green]{totalConverted}[/]/{vidFiles.Count} files{failureInfo} " +
            $"in {stopwatch.Elapsed.TotalSeconds:F2}s");

        cancellationToken.ThrowIfCancellationRequested();
        return totalFailed > 0 ? 1 : 0;
    }

    internal static string[] SelectCandidatePaths(IEnumerable<string> paths)
    {
        return paths
            .Where(static path => Path.GetExtension(path).Equals(
                ".vid", StringComparison.OrdinalIgnoreCase))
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
        bool writeFrames,
        CancellationToken cancellationToken)
    {
        return writeFrames
            ? Vid1VideoConverter.DecodeNativeFrames(file, destination, cancellationToken)
            : Vid1VideoConverter.ConvertToMp4(
                file,
                destination,
                cancellationToken: cancellationToken);
    }
}
