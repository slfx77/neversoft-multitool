using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class SmafRenderCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "Original HandyPhone SMAF score" };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/smaf",
            Description = "WAV and complete score/synthesis manifest directory"
        };
        var command = new Command("smaf-render",
            "Render SMAF voices and timed controls using the portable FM audition model");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.SetAction((result, token) =>
            Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!, token)));
        return command;
    }

    internal static int Execute(string input, string output, CancellationToken token = default)
    {
        var result = SmafAudio.ConvertToWav(new FileSystemAssetSource(input), Path.GetFileNameWithoutExtension(input),
            output, token);
        AnsiConsole.MarkupLine(result.Success
            ? $"[green]Rendered WAV and complete SMAF metadata.[/] {Markup.Escape(result.Notice ?? "")}"
            : $"[red]SMAF rendering failed:[/] {Markup.Escape(result.ErrorMessage ?? "Unknown error")}");
        return result.Success ? 0 : 1;
    }
}
