using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class Ps2SceneCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var texPathOption = new Option<string?>("--tex")
        {
            Description = CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.texPathOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.verboseOption.Help")
        };
        var skeletonOption = new Option<string?>("--ske")
        {
            Description =
                CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.skeletonOption.Help")
        };
        var worldzoneOption = new Option<bool>("--worldzone")
        {
            Description =
                CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.worldzoneOption.Help")
        };
        var worldzoneCombinedOption = new Option<bool>("--worldzone-combined")
        {
            Description =
                CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.worldzoneCombinedOption.Help")
        };
        var worldzoneDebugTexturesOption = new Option<bool>("--worldzone-debug-textures")
        {
            Description =
                CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.worldzoneDebugTexturesOption.Help")
        };
        var worldzoneDebugLeafColorsOption = new Option<bool>("--worldzone-debug-leaf-colors")
        {
            Description =
                CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.worldzoneDebugLeafColorsOption.Help")
        };
        var worldzoneTimeOfDayOption = new Option<string>("--worldzone-time-of-day")
        {
            Description =
                CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.worldzoneTimeOfDayOption.Help"),
            DefaultValueFactory = _ => "all"
        };
        var worldzoneScaleOption = new Option<float>("--worldzone-scale")
        {
            Description =
                CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.worldzoneScaleOption.Help"),
            DefaultValueFactory = _ => 1f
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("ps2scene", CliHelp.Get("CLI.Help.Ps2SceneCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(texPathOption);
        command.Options.Add(verboseOption);
        command.Options.Add(skeletonOption);
        command.Options.Add(worldzoneOption);
        command.Options.Add(worldzoneCombinedOption);
        command.Options.Add(worldzoneDebugTexturesOption);
        command.Options.Add(worldzoneDebugLeafColorsOption);
        command.Options.Add(worldzoneTimeOfDayOption);
        command.Options.Add(worldzoneScaleOption);
        command.Options.Add(formatOption);
        command.Options.Add(blenderHelperOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var texPath = parseResult.GetValue(texPathOption);
            var verbose = parseResult.GetValue(verboseOption);
            var skePath = parseResult.GetValue(skeletonOption);
            var worldzone = parseResult.GetValue(worldzoneOption);
            var worldzoneDebugTextures = parseResult.GetValue(worldzoneDebugTexturesOption);
            var worldzoneDebugLeafColors = parseResult.GetValue(worldzoneDebugLeafColorsOption);
            var worldzoneTimeOfDayText = parseResult.GetValue(worldzoneTimeOfDayOption);
            var worldzoneScale = parseResult.GetValue(worldzoneScaleOption);
            if (!MeshExportCliOptions.ValidateFormat(parseResult.GetValue(formatOption), out var format))
            {
                return Task.FromResult(1);
            }

            var blenderHelper = parseResult.GetValue(blenderHelperOption);

            if (worldzone)
            {
                if (!TryParseWorldzoneTimeOfDay(worldzoneTimeOfDayText, out var worldzoneTimeOfDay))
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.ErrorWorldzoneTimeOfDayMust"));
                    return Task.FromResult(1);
                }

                if (!float.IsFinite(worldzoneScale) || worldzoneScale <= 0f)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.ErrorWorldzoneScaleMustBeA"));
                    return Task.FromResult(1);
                }

                if (worldzoneDebugTextures || worldzoneDebugLeafColors)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.ErrorWorldzoneDebugTexturesAndWorldzone"));
                    return Task.FromResult(1);
                }

                return Task.FromResult(ExecuteWorldzone(
                    input,
                    output,
                    texPath,
                    format,
                    blenderHelper,
                    worldzoneTimeOfDay,
                    worldzoneScale,
                    verbose,
                    cancellationToken));
            }

            return Task.FromResult(Execute(input, output, texPath, verbose, skePath, format, blenderHelper,
                cancellationToken));
        });

        return command;
    }

    /// <summary>Exports one recognized worldzone while reporting confirmed outputs retained after a later writer failure.</summary>
    /// <param name="input">Original physical worldzone package.</param>
    /// <param name="output">Destination root, including the existing empty-directory failure behavior.</param>
    /// <param name="texPath">Optional independent texture companion.</param>
    /// <param name="format">Selected model writers.</param>
    /// <param name="blenderHelperPath">Optional explicitly selected Blender helper.</param>
    /// <param name="timeOfDay">Worldzone geometry variant selection.</param>
    /// <param name="coordinateScale">Existing world coordinate scale.</param>
    /// <param name="verbose">Whether to report completed writer paths.</param>
    /// <param name="cancellationToken">Original processing token.</param>
    /// <returns>Zero for complete export or an unrecognized package; one for invalid input or any export failure.</returns>
    /// <exception cref="OperationCanceledException">The original cancellation exception propagates after reporting retained outputs.</exception>
    private static int ExecuteWorldzone(
        string input,
        string output,
        string? texPath,
        MeshOutputFormat format,
        string? blenderHelperPath,
        WorldzoneTimeOfDay timeOfDay,
        float coordinateScale,
        bool verbose,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.ErrorWorldzoneRequiresAnExistingPak", Markup.Escape(input)));
            return 1;
        }

        if (!Ps2WorldzoneDetection.IsWorldzonePak(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.NoMdlEntriesFoundIn", Markup.Escape(input)));
            return 0;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Ps2Scene.WorldzoneModelDocumentExportFormatTimeOf",
            Path.GetFileName(input),
            format.ToString().ToLowerInvariant(),
            timeOfDay.ToString().ToLowerInvariant(),
            coordinateScale));

        var stopwatch = Stopwatch.StartNew();
        var publishedPaths = new List<string>();
        try
        {
            var result = MeshExportCliOptions.ExportFile(
                input,
                output,
                ModelSourceKind.Ps2Worldzone,
                format,
                blenderHelperPath,
                cancellationToken,
                MeshExportCliOptions.StripKnownExtension(input),
                Ps2SceneSubFormat.PakWorldzone,
                texturePath: texPath,
                worldzoneTimeOfDay: timeOfDay,
                worldzoneScale: coordinateScale,
                onPublished: publication => publishedPaths.AddRange(publication.OutputPaths));

            if (result.OutputPaths.Count == 0)
            {
                throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog, "CLI.Console.Ps2Scene.MeshExportProducedNoOutput"));
            }

            stopwatch.Stop();

            if (verbose && result.OutputPaths.Count > 0)
            {
                foreach (var path in result.OutputPaths)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.Wrote", Markup.Escape(path)));
                }
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.Ps2Scene.WorldzoneTrianglesMaterialsTexturesInS",
                result.Triangles,
                result.MaterialCount,
                result.TextureCount,
                stopwatch.Elapsed.TotalSeconds));
            return 0;
        }
        catch (OperationCanceledException)
        {
            MeshExportCliOptions.ReportRetainedOutputs(input, output, publishedPaths);
            throw;
        }
        catch (Exception ex) when (MeshExportCliOptions.HasPendingRetirement(ex))
        {
            MeshExportCliOptions.ReportRetainedOutputs(input, output, publishedPaths);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
        {
            stopwatch.Stop();
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.Error", Markup.Escape(ex.Message)));
            MeshExportCliOptions.ReportRetainedOutputs(input, output, publishedPaths);
            return 1;
        }
    }

    private static bool TryParseWorldzoneTimeOfDay(
        string? value,
        out WorldzoneTimeOfDay timeOfDay)
    {
        switch ((value ?? "all").Trim().ToLowerInvariant())
        {
            case "all":
                timeOfDay = WorldzoneTimeOfDay.All;
                return true;
            case "day":
                timeOfDay = WorldzoneTimeOfDay.Day;
                return true;
            case "night":
                timeOfDay = WorldzoneTimeOfDay.Night;
                return true;
            default:
                timeOfDay = default;
                return false;
        }
    }

    private static int Execute(string input, string output,
        string? texPath, bool verbose, string? skePath, MeshOutputFormat format,
        string? blenderHelperPath, CancellationToken cancellationToken)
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
                .Where(IsPs2SceneFile)
                .ToList();
        }
        else
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.ErrorPathNotFound", Markup.Escape(input)));
            return 1;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.NoPS2SceneFilesFound"));
            return 0;
        }

        // Probe for unsupported files (THAW .skin.ps2, Xbox/PC scene files)
        var (supported, unsupported) = FormatProbe.PartitionFiles(files, FormatProbe.ProbeMesh);
        if (unsupported.Count > 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.Ps2Scene.FoundFilesSupportedUnsupported",
                files.Count,
                supported.Count,
                unsupported.Count));
            foreach (var (fileName, reason) in unsupported)
            {
                AnsiConsole.MarkupLine($"  [yellow]\u26a0[/] {Markup.Escape(fileName)}: {Markup.Escape(reason)}");
            }

            files = supported;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.NoSupportedPS2SceneFilesTo"));
            return 0;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ps2Scene.FoundPS2SceneFileS", files.Count));
        return MeshExportCliOptions.ExportFiles(
            files,
            output,
            ModelSourceKind.Ps2Scene,
            format,
            blenderHelperPath,
            verbose,
            cancellationToken,
            MeshExportCliOptions.StripKnownExtension,
            MeshExportCliOptions.DetectPs2SceneSubFormat,
            texturePath: texPath,
            skeletonPath: skePath,
            inputRoot: Directory.Exists(input) ? input : null);
    }

    private static bool IsPs2SceneFile(string path)
    {
        var route = MeshTypeDetector.DetectByName(Path.GetFileName(path));
        return route.Kind == MeshFileKind.Ps2Scene
               || route is { Kind: MeshFileKind.None, RequiresContentProbe: true };
    }
}
