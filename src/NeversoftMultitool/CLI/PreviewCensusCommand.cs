// SPDX-License-Identifier: 0BSD
#if WINDOWS_GUI
using System.CommandLine;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Lists, without a window, which Models and Levels rows the native view draws and which still need the WebView
///     viewer, as tab-separated rows per file and clip.
/// </summary>
internal static class PreviewCensusCommand
{
    /// <summary>The verb that selects this command.</summary>
    internal const string CommandName = "preview-census";

    /// <summary>Creates the command with its help resolved from the current catalog.</summary>
    /// <returns>The command, whose action returns the run's exit code.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputs = new Argument<string[]>("inputs")
        {
            Arity = ArgumentArity.OneOrMore,
            Description = CliHelp.Get("CLI.Help.PreviewCensusCommand.Create.inputs.Help")
        };
        var tsv = new Option<string>("--tsv")
        {
            Required = true,
            Description = CliHelp.Get("CLI.Help.PreviewCensusCommand.Create.tsv.Help")
        };
        var clips = new Option<int>("--clips")
        {
            DefaultValueFactory = _ => 3,
            Description = CliHelp.Get("CLI.Help.PreviewCensusCommand.Create.clips.Help")
        };
        var command = new Command(CommandName, CliHelp.Get("CLI.Help.PreviewCensusCommand.Create.command.Help"));
        command.Arguments.Add(inputs);
        command.Options.Add(tsv);
        command.Options.Add(clips);
        command.SetAction(async (parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            var error = parsed.InvocationConfiguration.Error;
            var paths = parsed.GetValue(inputs) ?? [];
            if (paths.FirstOrDefault(static path => !File.Exists(path) && !Directory.Exists(path)) is { } missing)
            {
                await error.WriteLineAsync(CliHelp.Format("CLI.Console.PreviewCensus.MissingInput", missing))
                    .ConfigureAwait(false);
                return 1;
            }
            var clipLimit = parsed.GetValue(clips);
            if (clipLimit is < 0 or > 10000)
            {
                await error.WriteLineAsync(CliHelp.Get("CLI.Console.PreviewCensus.ClipsRange")).ConfigureAwait(false);
                return 1;
            }
            var target = parsed.GetValue(tsv) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(target) || Directory.Exists(target))
            {
                await error.WriteLineAsync(CliHelp.Format("CLI.Console.PreviewCensus.OutputInvalid", target))
                    .ConfigureAwait(false);
                return 1;
            }
            return await PreviewFallbackCensus.RunAsync(paths, Path.GetFullPath(target), clipLimit,
                parsed.InvocationConfiguration.Output, token).ConfigureAwait(false);
        });
        return command;
    }
}
#endif
