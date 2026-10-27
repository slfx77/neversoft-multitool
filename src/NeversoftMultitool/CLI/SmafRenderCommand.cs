using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Runs the existing portable SMAF audition workflow through the registered audio conversion operation.</summary>
public static class SmafRenderCommand
{
    /// <summary>Creates the SMAF rendering command with its original input and output-directory default.</summary>
    /// <returns>The command bound to the existing synchronous conversion boundary.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.SmafRenderCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/smaf",
            Description = CliHelp.Get("CLI.Help.SmafRenderCommand.Create.output.Help")
        };
        var command = new Command("smaf-render",
            CliHelp.Get("CLI.Help.SmafRenderCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.SetAction((result, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, token));
        });
        return command;
    }

    /// <summary>Renders one original SMAF source while retaining its existing filenames, metadata and console result.</summary>
    /// <param name="input">The original physical SMAF score path.</param>
    /// <param name="output">The existing WAV and complete score/synthesis manifest directory.</param>
    /// <param name="token">The original command cancellation token.</param>
    /// <returns>Zero for the decoder's successful result, or one for its ordinary failure result.</returns>
    /// <exception cref="OperationCanceledException">Parsing, rendering or publication is canceled.</exception>
    /// <remarks>Decoder failures retaining unfinished cleanup ownership propagate unchanged to the caller.</remarks>
    internal static int Execute(string input, string output, CancellationToken token = default)
    {
        var source = new FileSystemAssetSource(input);
        var request = new AudioConversionRequest(source, source.EntryName, "SMAF", output,
            Path.GetFileNameWithoutExtension(input));
        var result = AudioConversionOperations.Execute(request, token);
        AnsiConsole.MarkupLine(result.Success ? CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.SmafRender.RenderedWAVAndCompleteSMAFMetadata",
            Markup.Escape(result.Notice ?? "")) : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.SmafRender.SMAFRenderingFailed", Markup.Escape(result.ErrorMessage ?? CliHelp.Format(CliHelp.Catalog, "CLI.Console.SmafRender.UnknownError"))));
        return result.Success ? 0 : 1;
    }
}
