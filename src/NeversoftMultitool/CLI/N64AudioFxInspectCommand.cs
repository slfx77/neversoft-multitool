using System.CommandLine;
using NeversoftMultitool.Core.BinaryIO;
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
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioFxInspectCommand.Create.inputArgument.Help")
        };
        var pointerOption = new Option<string?>("--pointer")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioFxInspectCommand.Create.pointerOption.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioFxInspectCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => Path.Combine("TestOutput", "n64-sound-tools-fx.json")
        };

        var command = new Command(
            "n64-audio-fx-inspect",
            CliHelp.Get("CLI.Help.N64AudioFxInspectCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(pointerOption);
        command.Options.Add(outputOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var presentation = CliHelp.Use(strings);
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
        string jsonPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var presentation = CliHelp.Use(CliHelp.Catalog);
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioFxInspect.MissingInput",
                Markup.Escape(input)));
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
                CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioFxInspect.Complete",
                    sources.FxBank.Components.Count,
                    sources.FxBank.LocalWaveMap.Count,
                    Markup.Escape(jsonPath)));
            return 0;
        }
        catch (Exception ex) when (TransactionalOutputFile.GetPendingTextRetirement(ex) is null &&
                                   ex is (InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioFxInspect.Error",
                Markup.Escape(ex.Message)));
            return 1;
        }
    }

    internal static N64SoundToolsFxInputSources SelectCarvedSources(
        IReadOnlyList<N64AssetCarver.CarvedAsset> assets)
    {
        return N64SoundToolsFxInputResolver.SelectCarvedSources(assets);
    }
}
