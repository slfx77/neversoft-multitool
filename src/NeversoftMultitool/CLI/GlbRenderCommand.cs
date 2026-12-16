using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class GlbRenderCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.outputOption.Help")
        };
        var sizeOption = new Option<int>("-s", "--size")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.sizeOption.Help"),
            DefaultValueFactory = _ => 512
        };
        var azimuthOption = new Option<float>("--azimuth")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.azimuthOption.Help"),
            DefaultValueFactory = _ => -90f
        };
        var elevationOption = new Option<float>("--elevation")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.elevationOption.Help"),
            DefaultValueFactory = _ => 10f
        };
        var presetOption = new Option<string?>("--preset")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.presetOption.Help")
        };
        var animIndexOption = new Option<int?>("--anim-index")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.animIndexOption.Help")
        };
        var timeOption = new Option<float?>("--time")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.timeOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.verboseOption.Help")
        };
        var cameraEyeOption = new Option<string?>(ViewPose.EyeOptionName)
        {
            Description =
                CliHelp.Get("CLI.Help.GlbRenderCommand.Create.cameraEyeOption.Help")
        };
        var cameraYawOption = new Option<float>(ViewPose.YawOptionName)
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.cameraYawOption.Help"),
            DefaultValueFactory = _ => ViewPose.Unsupplied
        };
        var cameraPitchOption = new Option<float>(ViewPose.PitchOptionName)
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.cameraPitchOption.Help"),
            DefaultValueFactory = _ => ViewPose.Unsupplied
        };
        var cameraFovOption = new Option<float>(ViewPose.FovOptionName)
        {
            Description = CliHelp.Format("CLI.Help.GlbRenderCommand.Create.cameraFovOption.Help", ViewPose.DefaultFovDegrees),
            DefaultValueFactory = _ => ViewPose.Unsupplied
        };
        var cameraSizeOption = new Option<string?>(ViewPose.SizeOptionName)
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.cameraSizeOption.Help")
        };
        var affineOption = new Option<bool>("--affine-textures")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.affineOption.Help")
        };
        var probeOption = new Option<bool>("--probe")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.probeOption.Help")
        };
        var probeAtOption = new Option<string?>("--probe-at")
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.probeAtOption.Help")
        };

        var command = new Command("glb-render", CliHelp.Get("CLI.Help.GlbRenderCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(sizeOption);
        command.Options.Add(azimuthOption);
        command.Options.Add(elevationOption);
        command.Options.Add(presetOption);
        command.Options.Add(animIndexOption);
        command.Options.Add(timeOption);
        command.Options.Add(verboseOption);
        command.Options.Add(cameraEyeOption);
        command.Options.Add(cameraYawOption);
        command.Options.Add(cameraPitchOption);
        command.Options.Add(cameraFovOption);
        command.Options.Add(cameraSizeOption);
        command.Options.Add(affineOption);
        command.Options.Add(probeOption);
        command.Options.Add(probeAtOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption);
            var size = parseResult.GetValue(sizeOption);
            var azimuth = parseResult.GetValue(azimuthOption);
            var elevation = parseResult.GetValue(elevationOption);
            var preset = parseResult.GetValue(presetOption);
            var animIndex = parseResult.GetValue(animIndexOption);
            var time = parseResult.GetValue(timeOption);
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
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.GlbRender.Error", Markup.Escape(poseError!)));
                return Task.FromResult(1);
            }

            if (!TryCreateProbeRequest(
                    parseResult.GetValue(probeOption),
                    parseResult.GetValue(probeAtOption),
                    pose,
                    out var probe,
                    out var probeError))
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.GlbRender.Error", Markup.Escape(probeError!)));
                return Task.FromResult(1);
            }

            return Task.FromResult(Execute(
                input, output, size, azimuth, elevation, preset, animIndex, time, verbose,
                cancellationToken: cancellationToken,
                pose: pose is { } camera ? camera with { HasAffineTextures = parseResult.GetValue(affineOption) } : null, probe: probe));
        });

        return command;
    }

    /// <summary>
    ///     Resolve the probe pixel, defaulting to the centre of the frame.
    /// </summary>
    /// <remarks>
    ///     A probe needs an origin and a direction, so it is only meaningful with an
    ///     explicit camera — the azimuth/elevation path has neither.
    /// </remarks>
    internal static bool TryCreateProbeRequest(
        bool probe, string? probeAt, ViewPose? pose,
        out ProbeRequest? request, out string? error)
    {
        request = null;
        error = null;

        if (!probe && string.IsNullOrWhiteSpace(probeAt))
        {
            return true;
        }

        if (pose is not { } camera)
        {
            error = CliHelp.Format(CliHelp.Catalog, "CLI.Console.GlbRender.ProbeRequiresACameraPassX", ViewPose.EyeOptionName);
            return false;
        }

        if (string.IsNullOrWhiteSpace(probeAt))
        {
            request = new ProbeRequest(camera.Width / 2, camera.Height / 2);
            return true;
        }

        var parts = probeAt.Split(',');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var x) ||
            !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var y))
        {
            error = CliHelp.Format(CliHelp.Catalog, "CLI.Console.GlbRender.ProbeAtMustBeTwoComma");
            return false;
        }

        if (x < 0 || y < 0 || x >= camera.Width || y >= camera.Height)
        {
            error = CliHelp.Format(CliHelp.Catalog, "CLI.Console.GlbRender.ProbeAtMustLieInsideThe", camera.Width, camera.Height);
            return false;
        }

        request = new ProbeRequest(x, y);
        return true;
    }

    internal static int Execute(
        string input,
        string? output,
        int longEdge,
        float azimuth,
        float elevation,
        string? preset,
        int? animIndex,
        float? time,
        bool verbose,
        ViewPose? pose = null,
        ProbeRequest? probe = null,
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
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.GlbRender.FoundGlbFiles", files.Count));
        }
        else
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.GlbRender.InputNotFound", Markup.Escape(input)));
            return 1;
        }

        if (!TryGetViews(preset, azimuth, elevation, out var views))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.GlbRender.UnknownPresetSupportedObjectReview",
                Markup.Escape(preset!)));
            return 1;
        }

        if (pose != null && !string.IsNullOrWhiteSpace(preset))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.GlbRender.ErrorPresetRendersFixedOrbitViews",
                ViewPose.EyeOptionName));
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
                        "CLI.Console.GlbRender.ErrorMultipleGLBInputsMapTo",
                        Markup.Escape(duplicateOutput + ".png")));
                }

                return 1;
            }
        }

        // With an explicit output root, only colliding stems mirror their source
        // directories. The default beside-source layout is already collision-safe
        // and retains the filesystem enumeration order and historical names.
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
        var fail = 0;
        var useViewSuffix = views.Count > 1;

        foreach (var planned in outputPlan)
        {
            var file = planned.File;
            var plannedOutput = output == null || string.IsNullOrEmpty(planned.Subdirectory)
                ? output
                : Path.Combine(output, planned.Subdirectory);

            foreach (var view in views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pngPath = GetOutputPath(
                    file,
                    plannedOutput,
                    planned.Stem,
                    view,
                    useViewSuffix,
                    animIndex,
                    time);
                if (verbose)
                {
                    var angleLabel = pose is { } camera
                        ? $"eye={camera.Eye.X:0.##},{camera.Eye.Y:0.##},{camera.Eye.Z:0.##}"
                        : $"az={view.Azimuth:0.##}, el={view.Elevation:0.##}";
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.GlbRender.Rendering",
                        Markup.Escape(Path.GetFileName(file)),
                        Markup.Escape(view.Name),
                        angleLabel,
                        Markup.Escape(pngPath)));
                }

                try
                {
                    GlbRenderer.RenderToFile(
                        file, pngPath, longEdge, view.Azimuth, view.Elevation, animIndex, time, pose);
                    success++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.GlbRender.FAIL",
                        Markup.Escape(Path.GetFileName(file)),
                        Markup.Escape(view.Name),
                        Markup.Escape(ex.Message)));
                    fail++;
                }
            }

            if (probe is { } request && pose is { } probeCamera)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var scene = GlbRenderer.LoadScene(file, animIndex, time);
                    var direction = ViewProbe.RayDirection(
                        probeCamera, request.PixelX, request.PixelY);
                    ProbeReporter.Report(
                        file, probeCamera, request,
                        ViewProbe.Cast(scene, probeCamera.Eye, direction));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.GlbRender.ProbeFailed",
                        Markup.Escape(Path.GetFileName(file)),
                        Markup.Escape(ex.Message)));
                    fail++;
                }
            }
        }

        sw.Stop();
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.GlbRender.DoneRenderedFailedS",
            success,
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

    private static bool TryGetViews(string? preset, float azimuth, float elevation,
        out IReadOnlyList<RenderView> views)
    {
        if (string.IsNullOrWhiteSpace(preset))
        {
            views = [new RenderView("default", azimuth, elevation)];
            return true;
        }

        if (string.Equals(preset, "object-review", StringComparison.OrdinalIgnoreCase))
        {
            views = GlbRenderPresets.ObjectReview;
            return true;
        }

        views = [];
        return false;
    }

    private static string GetOutputPath(
        string inputFile, string? outputDir,
        string stem,
        RenderView view, bool useViewSuffix,
        int? animIndex, float? time)
    {
        var suffix = useViewSuffix ? "_" + view.Name : "";
        if (animIndex.HasValue || time.HasValue)
        {
            var index = animIndex ?? 0;
            var clampedTime = Math.Max(0f, time ?? 0f);
            var timeLabel = clampedTime.ToString("0.###", CultureInfo.InvariantCulture);
            suffix += $"_anim{index}_t{timeLabel}".Replace('.', 'p');
        }

        if (outputDir != null)
        {
            Directory.CreateDirectory(outputDir);
            return Path.Combine(outputDir, stem + suffix + ".png");
        }

        // Default: .png next to the .glb file
        var dir = Path.GetDirectoryName(inputFile) ?? ".";
        return Path.Combine(dir, stem + suffix + ".png");
    }
}
