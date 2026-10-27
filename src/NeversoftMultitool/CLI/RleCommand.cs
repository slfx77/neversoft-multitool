using System.Collections.Concurrent;
using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Rle;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class RleCommand
{
    /// <summary>Creates the existing bitmap command and retains failed input retirement for the command's lifetime.</summary>
    /// <returns>The unchanged CLI contract with command-scoped cleanup retry before a subsequent invocation.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.RleCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.RleCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var widthOption = new Option<int>("-w", "--width")
        {
            Description = CliHelp.Get("CLI.Help.RleCommand.Create.widthOption.Help"),
            DefaultValueFactory = _ => 0
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.RleCommand.Create.verboseOption.Help")
        };

        var command = new Command("rle", CliHelp.Get("CLI.Help.RleCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(widthOption);
        command.Options.Add(verboseOption);

        // An embedded host may discard a failed invocation's exception while retaining its command.
        // Keep unfinished inputs reachable here until a later invocation explicitly retires them.
        var pendingRetirements = new ConcurrentDictionary<IAsyncDisposable, byte>(ReferenceEqualityComparer.Instance);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            await RetryPendingRetirementsAsync(pendingRetirements, cancellationToken).ConfigureAwait(false);
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var width = parseResult.GetValue(widthOption);
            var verbose = parseResult.GetValue(verboseOption);

            try
            {
                return Execute(input, output, width, verbose, cancellationToken);
            }
            catch (Exception error)
            {
                if (error.Data["RleCommand.PendingRetirement"] is IAsyncDisposable retirement)
                {
                    pendingRetirements.TryAdd(retirement, 0);
                }
                throw;
            }
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        int width,
        bool verbose,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Rle.ErrorDirectoryNotFound", Markup.Escape(input)));
            return 1;
        }

        var rleFiles = Directory.GetFiles(input)
            .Where(BitmapFile.IsSupportedExtension)
            .ToArray();

        if (rleFiles.Length == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Rle.NoSupportedBitmapFilesFoundIn"));
            return 0;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var outputPlan = BitmapOutputPathPlanner.Plan(rleFiles, input);

        Directory.CreateDirectory(output);
        var autoDetect = width == 0;
        AnsiConsole.MarkupLine(autoDetect ? CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Rle.FoundBitmapFileSWidthAuto",
            rleFiles.Length) : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Rle.FoundBitmapFileSWidthPx", rleFiles.Length, width));

        var stopwatch = Stopwatch.StartNew();
        var converted = 0;
        var failed = 0;

        foreach (var planned in outputPlan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var file = planned.Source;
            var filename = Path.GetFileName(file);
            var result = ExecuteWithInputRetirement(new BitmapConversionRequest(new FileSystemAssetSource(file),
                autoDetect ? null : width, Path.Combine(output, planned.RelativePngPath),
                BitmapConversionFailurePolicy.Propagate), cancellationToken);

            if (result.Success)
            {
                converted++;

                if (verbose)
                {
                    var autoTag = result.WidthAutoDetected ? CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Rle.Auto") : "";
                    var mipTag = result.LevelsWritten > 1 ? CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.Rle.Mip",
                        result.LevelsWritten - 1) : "";
                    AnsiConsole.MarkupLine(
                        $"  {Markup.Escape(filename)}: " +
                        $"[green]{result.Width}x{result.Height}[/]{autoTag}{mipTag}");
                }
            }
            else
            {
                failed++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.Rle.Error",
                        Markup.Escape(filename),
                        Markup.Escape(result.ErrorMessage ?? string.Empty)));
                }
            }
        }

        stopwatch.Stop();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Rle.ConvertedFilesInS",
            converted,
            rleFiles.Length,
            stopwatch.Elapsed.TotalSeconds));

        return failed > 0 ? 1 : 0;
    }

    /// <summary>Uses the registered bitmap converter while retaining original CLI exception and cleanup precedence.</summary>
    /// <param name="request">The original input, interpretation, output plan and CLI propagation policy.</param>
    /// <param name="cancellationToken">The original CLI token forwarded unchanged to conversion.</param>
    /// <returns>The converter's compact dimensions and output accounting.</returns>
    /// <remarks>A marked failure stops the existing command. Retirement is retried before propagation; a failed
    /// retry remains reachable from the same thrown exception and never permits the batch to advance.</remarks>
    internal static BitmapConversionOutcome ExecuteWithInputRetirement(BitmapConversionRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return BitmapConversionOperations.Execute(request, cancellationToken);
        }
        catch (Exception error)
        {
            if (BitmapConversion.GetRetirement(error) is { } retirement)
            {
                try
                {
                    retirement.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception cleanup)
                {
                    error.Data["RleCommand.PendingRetirement"] = retirement;
                    error.Data["RleCommand.InputCleanupFailure"] = cleanup;
                }
            }
            throw;
        }
    }

    /// <summary>Retries command-owned failed inputs before admitting any work from a later invocation.</summary>
    /// <param name="pending">The command-local collection of completed attempts whose input retirement still failed.</param>
    /// <param name="cancellationToken">The new invocation's original admission token.</param>
    /// <returns>Completion after every captured owner retired; a failed owner remains available for another retry.</returns>
    /// <exception cref="OperationCanceledException">The invocation was canceled before the next retirement attempt.</exception>
    /// <remarks>Only successful retirement removes an owner. Cleanup does not borrow the new invocation's inputs.</remarks>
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
}
