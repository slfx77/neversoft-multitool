using System.CommandLine;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.N64;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Produces an inspection-only JSON manifest for a paired N64 Sound Tools
///     PTR/WBK bank. Standalone files must be paired explicitly; a .z64 input
///     is paired only when its carve has exactly one structurally valid PTR
///     and one structurally compatible WBK after the content-magic prefilter.
/// </summary>
public static class N64AudioInspectCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioInspectCommand.Create.inputArgument.Help")
        };
        var waveOption = new Option<string?>("--wave")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioInspectCommand.Create.waveOption.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioInspectCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => Path.Combine("TestOutput", "n64-sound-tools.json")
        };

        var command = new Command(
            "n64-audio-inspect",
            CliHelp.Get("CLI.Help.N64AudioInspectCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(waveOption);
        command.Options.Add(outputOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var presentation = CliHelp.Use(strings);
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(waveOption),
                parseResult.GetValue(outputOption)!,
                cancellationToken));
        });
        return command;
    }

    internal static int Execute(
        string input,
        string? wavePath,
        string jsonPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var presentation = CliHelp.Use(CliHelp.Catalog);
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioInspect.MissingInput",
                Markup.Escape(input)));
            return 1;
        }

        try
        {
            var sources = N64SoundToolsInputResolver.Resolve(input, wavePath);
            cancellationToken.ThrowIfCancellationRequested();
            // Complete both-file validation and JSON materialization before
            // creating or replacing the destination.
            var bank = N64SoundToolsBank.Parse(sources.PointerData, sources.WaveData);
            cancellationToken.ThrowIfCancellationRequested();
            SourceSafeOutputFile.RejectSourceAliases(jsonPath, input, wavePath);
            var json = N64SoundToolsBankJsonExporter.Serialize(
                sources.PointerSource,
                sources.WaveSource,
                bank);
            cancellationToken.ThrowIfCancellationRequested();
            SourceSafeOutputFile.WriteAllTextTransactionally(
                jsonPath,
                json,
                [input, wavePath],
                cancellationToken);
            AnsiConsole.MarkupLine(
                CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioInspect.Complete",
                    bank.PointerBank.Waves.Count,
                    bank.PointerBank.Waves.Count(static wave => wave.Loop != null),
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
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioInspect.Error",
                Markup.Escape(ex.Message)));
            return 1;
        }
    }

    internal static N64SoundToolsInputSources ResolveSources(string input, string? wavePath)
    {
        return N64SoundToolsInputResolver.Resolve(input, wavePath);
    }

    internal static N64SoundToolsInputSources SelectCarvedPair(
        IReadOnlyList<N64AssetCarver.CarvedAsset> assets)
    {
        return N64SoundToolsInputResolver.SelectCarvedPair(assets);
    }
}
