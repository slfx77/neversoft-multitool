using System.CommandLine;
using System.Diagnostics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class GlbGifCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.outputOption.Help")
        };
        var sizeOption = new Option<int>("-s", "--size")
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.sizeOption.Help"),
            DefaultValueFactory = _ => 512
        };
        var fpsOption = new Option<int>("--fps")
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.fpsOption.Help"),
            DefaultValueFactory = _ => 15
        };
        var animIndexOption = new Option<int?>("--anim-index")
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.animIndexOption.Help")
        };
        var azimuthOption = new Option<float>("--azimuth")
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.azimuthOption.Help"),
            DefaultValueFactory = _ => -90f
        };
        var elevationOption = new Option<float>("--elevation")
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.elevationOption.Help"),
            DefaultValueFactory = _ => 10f
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.verboseOption.Help")
        };
        var cameraEyeOption = new Option<string?>(ViewPose.EyeOptionName)
        {
            Description =
                CliHelp.Get("CLI.Help.GlbGifCommand.Create.cameraEyeOption.Help")
        };
        var cameraYawOption = new Option<float>(ViewPose.YawOptionName)
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.cameraYawOption.Help"),
            DefaultValueFactory = _ => ViewPose.Unsupplied
        };
        var cameraPitchOption = new Option<float>(ViewPose.PitchOptionName)
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.cameraPitchOption.Help"),
            DefaultValueFactory = _ => ViewPose.Unsupplied
        };
        var cameraFovOption = new Option<float>(ViewPose.FovOptionName)
        {
            Description = CliHelp.Format("CLI.Help.GlbGifCommand.Create.cameraFovOption.Help", ViewPose.DefaultFovDegrees),
            DefaultValueFactory = _ => ViewPose.Unsupplied
        };
        var cameraSizeOption = new Option<string?>(ViewPose.SizeOptionName)
        {
            Description = CliHelp.Get("CLI.Help.GlbGifCommand.Create.cameraSizeOption.Help")
        };

        var command = new Command("glb-gif", CliHelp.Get("CLI.Help.GlbGifCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(sizeOption);
        command.Options.Add(fpsOption);
        command.Options.Add(animIndexOption);
        command.Options.Add(azimuthOption);
        command.Options.Add(elevationOption);
        command.Options.Add(verboseOption);
        command.Options.Add(cameraEyeOption);
        command.Options.Add(cameraYawOption);
        command.Options.Add(cameraPitchOption);
        command.Options.Add(cameraFovOption);
        command.Options.Add(cameraSizeOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption);
            var size = parseResult.GetValue(sizeOption);
            var fps = parseResult.GetValue(fpsOption);
            var animIndex = parseResult.GetValue(animIndexOption);
            var azimuth = parseResult.GetValue(azimuthOption);
            var elevation = parseResult.GetValue(elevationOption);
            var verbose = parseResult.GetValue(verboseOption);

            if (!ViewPose.TryCreate(
                    parseResult.GetValue(cameraEyeOption),
                    parseResult.GetValue(cameraYawOption),
                    parseResult.GetValue(cameraPitchOption),
                    parseResult.GetValue(cameraFovOption),
                    parseResult.GetValue(cameraSizeOption),
                    size,
                    out var pose,
                    out var poseError))
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.GlbGif.Error", Markup.Escape(poseError!)));
                return Task.FromResult(1);
            }

            return Task.FromResult(Execute(
                input, output, size, fps, animIndex, azimuth, elevation, verbose,
                cancellationToken: cancellationToken, pose: pose));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string? output,
        int longEdge,
        int fps,
        int? animIndex,
        float azimuth,
        float elevation,
        bool verbose,
        ViewPose? pose = null,
        CancellationToken cancellationToken = default)
    {
        List<string> files;

        if (File.Exists(input))
        {
            files = [input];
        }
        else if (Directory.Exists(input))
        {
            files = SelectCandidatePaths(
                    Directory.EnumerateFiles(input, "*", SearchOption.AllDirectories))
                .ToList();
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.GlbGif.FoundGlbFiles", files.Count));
        }
        else
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.GlbGif.InputNotFound", Markup.Escape(input)));
            return 1;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (output == null)
        {
            var duplicateOutputs = FindDuplicateBesideSourceOutputs(files);
            if (duplicateOutputs.Length > 0)
            {
                foreach (var duplicateOutput in duplicateOutputs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.GlbGif.ErrorMultipleGLBInputsMapTo",
                        Markup.Escape(duplicateOutput + ".gif")));
                }

                return 1;
            }
        }

        // With an explicit output root, only colliding stems mirror their source
        // directories. The default beside-source layout is already collision-safe
        // and retains the historical names.
        var inputRoot = Directory.Exists(input) ? input : null;
        var outputPlan = output == null
            ? files.Select(static file => new MeshOutputPathPlanner.PlannedOutput(
                file,
                "",
                Path.GetFileNameWithoutExtension(file))).ToList()
            : MeshOutputPathPlanner.Plan(
                files,
                static file => Path.GetFileNameWithoutExtension(file),
                inputRoot);

        var sw = Stopwatch.StartNew();
        var success = 0;
        var skipped = 0;
        var fail = 0;

        foreach (var planned in outputPlan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var file = planned.File;
            var stem = planned.Stem;
            if (animIndex.HasValue)
            {
                stem += $"_anim{animIndex.Value}";
            }

            var plannedOutput = output == null || string.IsNullOrEmpty(planned.Subdirectory)
                ? output
                : Path.Combine(output, planned.Subdirectory);
            var gifPath = plannedOutput != null
                ? Path.Combine(plannedOutput, stem + ".gif")
                : Path.Combine(Path.GetDirectoryName(file) ?? ".", stem + ".gif");

            try
            {
                var fileSw = Stopwatch.StartNew();
                var (frameCount, duration) = GlbGifRenderer.RenderToFile(
                    file, gifPath, longEdge, fps, azimuth, elevation, animIndex, pose);
                fileSw.Stop();

                if (frameCount == 0)
                {
                    if (verbose)
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.GlbGif.NoAnimationSkipped",
                            Markup.Escape(Path.GetFileName(file))));
                    }

                    skipped++;
                }
                else
                {
                    success++;
                    if (verbose)
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.GlbGif.FramesSSRender",
                            Markup.Escape(Path.GetFileName(file)),
                            Markup.Escape(gifPath),
                            frameCount,
                            duration,
                            fileSw.Elapsed.TotalSeconds));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.GlbGif.FAIL",
                    Markup.Escape(Path.GetFileName(file)),
                    Markup.Escape(ex.Message)));
                fail++;
            }
        }

        sw.Stop();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.GlbGif.DoneRenderedSkippedFailedS",
            success,
            skipped,
            fail,
            sw.Elapsed.TotalSeconds));

        return fail > 0 ? 1 : 0;
    }

    internal static string[] SelectCandidatePaths(IEnumerable<string> paths)
    {
        return paths
            .Where(static path => Path.GetExtension(path)
                .Equals(".glb", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    internal static string[] FindDuplicateBesideSourceOutputs(IEnumerable<string> paths)
    {
        return paths
            .Select(static path => Path.GetFullPath(Path.Combine(
                Path.GetDirectoryName(path) ?? ".",
                Path.GetFileNameWithoutExtension(path))))
            .GroupBy(static output => output, StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .OrderBy(static output => output, StringComparer.Ordinal)
            .ToArray();
    }
}
