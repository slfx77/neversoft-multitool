using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class RwDffCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.RwDffCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.RwDffCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var texPathOption = new Option<string?>("--tex")
        {
            Description = CliHelp.Get("CLI.Help.RwDffCommand.Create.texPathOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.RwDffCommand.Create.verboseOption.Help")
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("rwdff",
            CliHelp.Get("CLI.Help.RwDffCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(texPathOption);
        command.Options.Add(verboseOption);
        command.Options.Add(formatOption);
        command.Options.Add(blenderHelperOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            cancellationToken.ThrowIfCancellationRequested();
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var texPath = parseResult.GetValue(texPathOption);
            var verbose = parseResult.GetValue(verboseOption);
            if (!MeshExportCliOptions.ValidateFormat(parseResult.GetValue(formatOption), out var format))
            {
                return Task.FromResult(1);
            }

            var blenderHelper = parseResult.GetValue(blenderHelperOption);

            return Task.FromResult(Execute(input, output, texPath, verbose, format, blenderHelper, cancellationToken));
        });

        return command;
    }

    internal static int Execute(string input, string output,
        string? texPath, bool verbose, MeshOutputFormat format, string? blenderHelperPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<string> files;

        if (File.Exists(input))
        {
            files = [input];
        }
        else if (Directory.Exists(input))
        {
            files = Directory.GetFiles(input, "*.*", SearchOption.AllDirectories)
                .Where(IsDffFile)
                .ToList();
        }
        else
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.RwDff.ErrorPathNotFound", Markup.Escape(input)));
            return 1;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.RwDff.NoRWDFFSKNFilesFound"));
            return 0;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.RwDff.FoundDFFFileS", files.Count));
        cancellationToken.ThrowIfCancellationRequested();
        return MeshExportCliOptions.ExportFiles(
            files,
            output,
            ModelSourceKind.RenderWareDff,
            format,
            blenderHelperPath,
            verbose,
            cancellationToken,
            texturePath: texPath,
            inputRoot: Directory.Exists(input) ? input : null);
    }

    private static bool IsDffFile(string path)
    {
        return MeshTypeDetector.DetectByName(Path.GetFileName(path)).Kind == MeshFileKind.RenderWareDff;
    }
}
