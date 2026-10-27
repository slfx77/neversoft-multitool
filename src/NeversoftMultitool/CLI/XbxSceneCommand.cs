using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class XbxSceneCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.XbxSceneCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.XbxSceneCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var texPathOption = new Option<string?>("--tex")
        {
            Description = CliHelp.Get("CLI.Help.XbxSceneCommand.Create.texPathOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.XbxSceneCommand.Create.verboseOption.Help")
        };
        var coordinateScaleOption = new Option<float>("--coordinate-scale", "--scale")
        {
            Description =
                CliHelp.Get("CLI.Help.XbxSceneCommand.Create.coordinateScaleOption.Help"),
            DefaultValueFactory = _ => 1f
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("xbxscene",
            CliHelp.Get("CLI.Help.XbxSceneCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(texPathOption);
        command.Options.Add(verboseOption);
        command.Options.Add(coordinateScaleOption);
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
            var coordinateScale = parseResult.GetValue(coordinateScaleOption);
            if (!MeshExportCliOptions.ValidateFormat(parseResult.GetValue(formatOption), out var format))
            {
                return Task.FromResult(1);
            }

            var blenderHelper = parseResult.GetValue(blenderHelperOption);
            if (!float.IsFinite(coordinateScale) || coordinateScale <= 0f)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.XbxScene.ErrorCoordinateScaleMustBeA"));
                return Task.FromResult(1);
            }

            return Task.FromResult(Execute(input, output, texPath, verbose, format, blenderHelper, coordinateScale,
                cancellationToken));
        });

        return command;
    }

    private static int Execute(string input, string output,
        string? texPath, bool verbose, MeshOutputFormat format, string? blenderHelperPath,
        float coordinateScale,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var files = CollectFiles(input);
        if (files == null)
        {
            return 1;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.XbxScene.NoXboxSceneFilesFound"));
            return 0;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.XbxScene.FoundXboxSceneFileS", files.Count));
        return MeshExportCliOptions.ExportFiles(
            files,
            output,
            ModelSourceKind.XbxScene,
            format,
            blenderHelperPath,
            verbose,
            cancellationToken,
            MeshExportCliOptions.StripKnownExtension,
            texturePath: texPath,
            worldzoneScale: coordinateScale,
            inputRoot: Directory.Exists(input) ? input : null);
    }

    private static List<string>? CollectFiles(string input)
    {
        if (File.Exists(input))
        {
            return [input];
        }

        if (Directory.Exists(input))
        {
            var allExts = XbxSceneFile.SupportedExtensions
                .Concat(ThawSceneFile.SupportedExtensions)
                .Distinct()
                .ToArray();
            return Directory.GetFiles(input, "*.*", SearchOption.AllDirectories)
                .Where(p => allExts.Any(ext => Path.GetFileName(p).EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.XbxScene.ErrorPathNotFound", Markup.Escape(input)));
        return null;
    }
}
