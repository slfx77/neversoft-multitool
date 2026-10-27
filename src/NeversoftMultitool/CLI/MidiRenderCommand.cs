using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Runs the existing explicit-library SoundFont audition through the registered MIDI conversion operation.</summary>
public static class MidiRenderCommand
{
    /// <summary>Creates the MIDI rendering command with its original options, requirements and output-directory default.</summary>
    /// <returns>The command bound to the existing synchronous conversion boundary.</returns>
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input") { Description = CliHelp.Get("CLI.Help.MidiRenderCommand.Create.input.Help") };
        var output = new Option<string>("-o", "--output")
        {
            DefaultValueFactory = _ => "TestOutput/midi",
            Description = CliHelp.Get("CLI.Help.MidiRenderCommand.Create.output.Help")
        };
        var library = new Option<string>("--library")
        { Required = true, Description = CliHelp.Get("CLI.Help.MidiRenderCommand.Create.library.Help") };
        var font = new Option<string>("--soundfont")
        { Required = true, Description = CliHelp.Get("CLI.Help.MidiRenderCommand.Create.font.Help") };
        var sequence = new Option<int?>("--sequence-index")
        { Description = CliHelp.Get("CLI.Help.MidiRenderCommand.Create.sequence.Help") };
        var command = new Command("midi-render",
            CliHelp.Get("CLI.Help.MidiRenderCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(output);
        command.Options.Add(library);
        command.Options.Add(font);
        command.Options.Add(sequence);
        command.SetAction((result, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return Task.FromResult(Execute(result.GetValue(input)!, result.GetValue(output)!,
            result.GetValue(library)!, result.GetValue(font)!, result.GetValue(sequence), token));
        });
        return command;
    }

    /// <summary>Renders one MIDI source with the original explicit synthesis inputs and optional sequence-specific stem.</summary>
    /// <param name="input">The original physical Standard MIDI File path.</param>
    /// <param name="output">The existing WAV and complete MIDI/provenance manifest directory.</param>
    /// <param name="library">The caller-selected FluidSynth native library path.</param>
    /// <param name="soundfont">The caller-selected SoundFont bank path.</param>
    /// <param name="sequenceIndex">The original optional independent sequence selection, also retained in the output stem.</param>
    /// <param name="token">The original command cancellation token.</param>
    /// <returns>Zero for the decoder's successful result, or one for its ordinary failure result.</returns>
    /// <exception cref="OperationCanceledException">Parsing, rendering or publication is canceled.</exception>
    /// <remarks>Decoder failures retaining unfinished cleanup ownership propagate unchanged to the caller.</remarks>
    internal static int Execute(string input, string output, string library, string soundfont,
        int? sequenceIndex = null, CancellationToken token = default)
    {
        var stem = Path.GetFileNameWithoutExtension(input);
        if (sequenceIndex.HasValue)
        {
            stem += $"_sequence_{sequenceIndex.Value:D3}";
        }

        var source = new FileSystemAssetSource(input);
        var request = new AudioConversionRequest(source, source.EntryName, "MIDI", output, stem,
            MidiOptions: new MidiRenderOptions(library, soundfont)) { MidiSequenceIndex = sequenceIndex };
        var result = AudioConversionOperations.Execute(request, token);
        AnsiConsole.MarkupLine(result.Success ? CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.MidiRender.RenderedWAVAndMIDIMetadata",
            Markup.Escape(result.Notice ?? "")) : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.MidiRender.MIDIRenderingFailed", Markup.Escape(result.ErrorMessage ?? CliHelp.Format(CliHelp.Catalog, "CLI.Console.MidiRender.UnknownError"))));
        return result.Success ? 0 : 1;
    }
}
