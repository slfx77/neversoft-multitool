using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class MidiRenderCommand
{
    public static Command Create()
    {
        var input = new Argument<string>("input") { Description = "Standard MIDI File to render" };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/midi",
            Description = "WAV and full MIDI/provenance manifest directory"
        };
        var library = new Option<string>("--library")
            { Required = true, Description = "FluidSynth 2.x native library beside its dependencies" };
        var font = new Option<string>("--soundfont")
            { Required = true, Description = "SoundFont bank defining the audition instruments" };
        var sequence = new Option<int?>("--sequence-index")
            { Description = "Independent sequence selection for format-2 MIDI" };
        var command = new Command("midi-render",
            "Render MIDI events and complete instrument releases to WAV using a selected SoundFont");
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(library);
        command.Options.Add(font);
        command.Options.Add(sequence);
        command.SetAction((result, token) => Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            result.GetValue(library)!, result.GetValue(font)!, result.GetValue(sequence), token)));
        return command;
    }

    internal static int Execute(string input, string output, string library, string soundfont,
        int? sequenceIndex = null, CancellationToken token = default)
    {
        var stem = Path.GetFileNameWithoutExtension(input);
        if (sequenceIndex.HasValue)
        {
            stem += $"_sequence_{sequenceIndex.Value:D3}";
        }

        var result = MidiAudio.ConvertToWav(new FileSystemAssetSource(input), stem, output,
            new MidiRenderOptions(library, soundfont), sequenceIndex, token);
        AnsiConsole.MarkupLine(result.Success
            ? $"[green]Rendered WAV and MIDI metadata.[/] {Markup.Escape(result.Notice ?? "")}"
            : $"[red]MIDI rendering failed:[/] {Markup.Escape(result.ErrorMessage ?? "Unknown error")}");
        return result.Success ? 0 : 1;
    }
}
