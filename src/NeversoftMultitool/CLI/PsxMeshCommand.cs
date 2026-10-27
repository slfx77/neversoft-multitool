using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class PsxMeshCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.PsxMeshCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.PsxMeshCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput/PsxMesh"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.PsxMeshCommand.Create.verboseOption.Help")
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("psx-mesh", CliHelp.Get("CLI.Help.PsxMeshCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.Options.Add(formatOption);
        command.Options.Add(blenderHelperOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            cancellationToken.ThrowIfCancellationRequested();
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);
            if (!MeshExportCliOptions.ValidateFormat(parseResult.GetValue(formatOption), out var format))
            {
                return Task.FromResult(1);
            }

            var blenderHelper = parseResult.GetValue(blenderHelperOption);

            return Task.FromResult(Execute(input, output, verbose, format, blenderHelper, cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        bool verbose,
        MeshOutputFormat format,
        string? blenderHelperPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<string> psxFiles;

        if (File.Exists(input))
        {
            psxFiles = [input];
        }
        else if (Directory.Exists(input))
        {
            psxFiles = DiscoverPsxFiles(input).ToList();
        }
        else
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxMesh.ErrorPathNotFound", Markup.Escape(input)));
            return 1;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (psxFiles.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxMesh.NoPsxFilesFound"));
            return 0;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxMesh.FoundPSXFileS", psxFiles.Count));
        cancellationToken.ThrowIfCancellationRequested();
        return MeshExportCliOptions.ExportFiles(
            psxFiles,
            output,
            ModelSourceKind.Psx,
            format,
            blenderHelperPath,
            verbose,
            cancellationToken,
            inputRoot: Directory.Exists(input) ? input : null);
    }

    internal static string[] DiscoverPsxFiles(string directory)
    {
        return Directory.GetFiles(directory, "*.psx", new EnumerationOptions
        {
            MatchCasing = MatchCasing.CaseInsensitive,
            RecurseSubdirectories = true
        });
    }
}
