using System.CommandLine;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.N64;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Writes an inspection-only manifest for one N64 Sound Tools BFX effects
///     bank, its conservative initial-event metadata, and its explicit or
///     uniquely carved PTR descriptor binding.
/// </summary>
public static class N64AudioFxInspectCommand
{
    public static Command Create()
    {
        var inputArgument = new Argument<string>("input")
        {
            Description = "Path to a Sound Tools BFX file or supported big-endian .z64 ROM"
        };
        var pointerOption = new Option<string?>("--pointer")
        {
            Description = "Explicit PTR path (required for a standalone BFX input)"
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = "Output BFX inspection JSON path",
            DefaultValueFactory = _ => Path.Combine("TestOutput", "n64-sound-tools-fx.json")
        };

        var command = new Command(
            "n64-audio-fx-inspect",
            "Inspect N64 Sound Tools BFX initial events and initial-wave-to-PTR bindings as JSON");
        command.Arguments.Add(inputArgument);
        command.Options.Add(pointerOption);
        command.Options.Add(outputOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(pointerOption),
                parseResult.GetValue(outputOption)!,
                cancellationToken));
        });
        return command;
    }

    internal static int Execute(
        string input,
        string? pointerPath,
        string jsonPath)
    {
        return Execute(input, pointerPath, jsonPath, CancellationToken.None);
    }

    internal static int Execute(
        string input,
        string? pointerPath,
        string jsonPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] File not found: {Markup.Escape(input)}");
            return 1;
        }

        try
        {
            // Resolve and validate the complete BFX/PTR binding before touching
            // the destination.
            var sources = N64SoundToolsFxInputResolver.Resolve(input, pointerPath);
            cancellationToken.ThrowIfCancellationRequested();
            SourceSafeOutputFile.RejectSourceAliases(jsonPath, input, pointerPath);
            var json = N64SoundToolsFxBankJsonExporter.Serialize(
                sources.FxBankSource,
                sources.PointerSource,
                sources.PointerBindingBasis,
                sources.FxBank,
                sources.PointerBank);
            cancellationToken.ThrowIfCancellationRequested();
            SourceSafeOutputFile.WriteAllTextTransactionally(
                jsonPath,
                json,
                [input, pointerPath],
                cancellationToken);
            AnsiConsole.MarkupLine(
                $"Wrote [green]{sources.FxBank.Components.Count}[/] opaque Sound Tools BFX component slices " +
                $"and [green]{sources.FxBank.LocalWaveMap.Count}[/] local-wave-to-PTR bindings to " +
                $"[green]{Markup.Escape(jsonPath)}[/] (initial events and exact continuation suffixes " +
                "classified conservatively; all other bytecode and cue ownership remain unresolved)");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    internal static N64SoundToolsFxInputSources ResolveSources(string input, string? pointerPath)
    {
        return N64SoundToolsFxInputResolver.Resolve(input, pointerPath);
    }

    internal static N64SoundToolsFxInputSources SelectCarvedSources(
        IReadOnlyList<N64AssetCarver.CarvedAsset> assets)
    {
        return N64SoundToolsFxInputResolver.SelectCarvedSources(assets);
    }
}
