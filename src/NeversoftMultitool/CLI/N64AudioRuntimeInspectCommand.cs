using System.CommandLine;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.N64;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Reports the executable-derived, ROM-global Sound Tools mixer output
///     profile for an evidence-matched audited final ROM. This route has
///     no standalone PTR/WBK mode and performs no wave playback.
/// </summary>
public static class N64AudioRuntimeInspectCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioRuntimeInspectCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.N64AudioRuntimeInspectCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => Path.Combine(
                "TestOutput", "n64-sound-tools-runtime-profile.json")
        };

        var command = new Command(
            "n64-audio-runtime-inspect",
            CliHelp.Get("CLI.Help.N64AudioRuntimeInspectCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.SetAction((parseResult, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var presentation = CliHelp.Use(strings);
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption)!,
                cancellationToken));
        });
        return command;
    }

    internal static int Execute(
        string input,
        string outputPath)
    {
        return Execute(input, outputPath, Resolve, CancellationToken.None);
    }

    internal static int Execute(
        string input,
        string outputPath,
        CancellationToken cancellationToken)
    {
        return Execute(input, outputPath, Resolve, cancellationToken);
    }

    internal static int Execute(
        string input,
        string outputPath,
        Func<string, N64SoundToolsRuntimeProfile> resolve,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var presentation = CliHelp.Use(CliHelp.Catalog);
        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioRuntimeInspect.MissingInput",
                Markup.Escape(input)));
            return 1;
        }

        try
        {
            var profile = resolve(input);
            cancellationToken.ThrowIfCancellationRequested();
            SourceSafeOutputFile.RejectSourceAliases(outputPath, input);
            var json = N64SoundToolsRuntimeProfileJsonExporter.Serialize(
                Path.GetFileName(input),
                profile);
            cancellationToken.ThrowIfCancellationRequested();
            SourceSafeOutputFile.WriteAllTextTransactionally(
                outputPath,
                json,
                [input],
                cancellationToken);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioRuntimeInspect.Complete",
                profile.MixerProfile.AiFrequencyReturnHz, Markup.Escape(outputPath)));
            return 0;
        }
        catch (Exception ex) when (TransactionalOutputFile.GetPendingTextRetirement(ex) is null &&
                                   ex is (InvalidDataException
                                       or IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or NotSupportedException))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.N64AudioRuntimeInspect.Error",
                Markup.Escape(ex.Message)));
            return 1;
        }
    }

    internal static N64SoundToolsRuntimeProfile Resolve(string input)
    {
        var classification = N64RomArchive.ClassifyRom(input);
        if (classification != "N64 ROM")
        {
            throw new InvalidDataException(classification ?? "runtime profile input must be a big-endian .z64 ROM");
        }

        var rom = File.ReadAllBytes(input);
        if (!N64RomArchive.TryReadMasterDirectory(rom, out _, out _, out var bootTable))
        {
            throw new InvalidDataException(
                "the ROM has no supported Edge of Reality master asset directory");
        }

        var boot = N64RomArchive.ExtractTable(rom, bootTable);
        return N64SoundToolsRuntimeProfileResolver.Resolve(rom, boot);
    }
}
