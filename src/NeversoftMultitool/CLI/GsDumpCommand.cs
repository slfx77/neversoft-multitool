using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats.GsDump;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class GsDumpCommand
{
    public static Command Create()
    {
        var strings = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => Path.Combine("TestOutput", "gsdump_audit")
        };
        var pngOption = new Option<string?>("--png")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.pngOption.Help")
        };
        var texOption = new Option<string?>("--tex")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.texOption.Help")
        };
        var maxDumpsOption = new Option<int?>("--max-dumps")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.maxDumpsOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.verboseOption.Help")
        };
        var jsonOnlyOption = new Option<bool>("--json-only")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.jsonOnlyOption.Help")
        };
        var probeXOption = new Option<int?>("--probe-x")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.probeXOption.Help")
        };
        var probeYOption = new Option<int?>("--probe-y")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.probeYOption.Help")
        };
        var probeOutOption = new Option<string?>("--probe-out")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.probeOutOption.Help")
        };
        var probeFbpOption = new Option<uint?>("--probe-fbp")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.probeFbpOption.Help")
        };
        var maxVsyncOption = new Option<int?>("--max-vsync")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.maxVsyncOption.Help")
        };
        var saveRtDirOption = new Option<string?>("--save-rt-dir")
        {
            Description =
                CliHelp.Get("CLI.Help.GsDumpCommand.Create.saveRtDirOption.Help")
        };
        var saveRtStartOption = new Option<int?>("--save-rt-start")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.saveRtStartOption.Help")
        };
        var saveRtCountOption = new Option<int?>("--save-rt-count")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.saveRtCountOption.Help")
        };
        var saveRtFbpOption = new Option<uint?>("--save-rt-fbp")
        {
            Description = CliHelp.Get("CLI.Help.GsDumpCommand.Create.saveRtFbpOption.Help")
        };
        var saveRtOnStateTransitionOption = new Option<bool>("--save-rt-on-state-transition")
        {
            Description =
                CliHelp.Get("CLI.Help.GsDumpCommand.Create.saveRtOnStateTransitionOption.Help")
        };
        var dumpVramRegionOption = new Option<string[]>("--dump-vram-region")
        {
            Description =
                CliHelp.Get("CLI.Help.GsDumpCommand.Create.dumpVramRegionOption.Help"),
            AllowMultipleArgumentsPerToken = true
        };
        var dumpFbpBuffersOption = new Option<bool>("--dump-fbp-buffers")
        {
            Description =
                CliHelp.Get("CLI.Help.GsDumpCommand.Create.dumpFbpBuffersOption.Help")
        };

        var dumpVerticesOption = new Option<bool>("--dump-vertices")
        {
            Description =
                CliHelp.Get("CLI.Help.GsDumpCommand.Create.dumpVerticesOption.Help")
        };

        var command = new Command("gsdump", CliHelp.Get("CLI.Help.GsDumpCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(pngOption);
        command.Options.Add(texOption);
        command.Options.Add(maxDumpsOption);
        command.Options.Add(verboseOption);
        command.Options.Add(jsonOnlyOption);
        command.Options.Add(probeXOption);
        command.Options.Add(probeYOption);
        command.Options.Add(probeOutOption);
        command.Options.Add(probeFbpOption);
        command.Options.Add(maxVsyncOption);
        command.Options.Add(saveRtDirOption);
        command.Options.Add(saveRtStartOption);
        command.Options.Add(saveRtCountOption);
        command.Options.Add(saveRtFbpOption);
        command.Options.Add(saveRtOnStateTransitionOption);
        command.Options.Add(dumpVramRegionOption);
        command.Options.Add(dumpFbpBuffersOption);
        command.Options.Add(dumpVerticesOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var presentation = CliHelp.Use(strings);
            return Task.FromResult(Execute(
                parseResult.GetValue(inputArgument)!,
                parseResult.GetValue(outputOption)!,
                parseResult.GetValue(pngOption),
                parseResult.GetValue(texOption),
                parseResult.GetValue(maxDumpsOption),
                parseResult.GetValue(verboseOption),
                parseResult.GetValue(jsonOnlyOption),
                parseResult.GetValue(probeXOption),
                parseResult.GetValue(probeYOption),
                parseResult.GetValue(probeOutOption),
                parseResult.GetValue(probeFbpOption),
                parseResult.GetValue(maxVsyncOption),
                parseResult.GetValue(saveRtDirOption),
                parseResult.GetValue(saveRtStartOption),
                parseResult.GetValue(saveRtCountOption),
                parseResult.GetValue(saveRtFbpOption),
                parseResult.GetValue(saveRtOnStateTransitionOption),
                parseResult.GetValue(dumpVramRegionOption),
                parseResult.GetValue(dumpFbpBuffersOption),
                parseResult.GetValue(dumpVerticesOption),
                cancellationToken));
        });

        return command;
    }

    internal static int Execute(
        string input,
        string output,
        string? pngPath,
        string? texPath,
        int? maxDumps,
        bool verbose,
        bool jsonOnly,
        int? probeX,
        int? probeY,
        string? probeOut,
        uint? probeFbp,
        int? maxVsync,
        string? saveRtDir,
        int? saveRtStart,
        int? saveRtCount,
        uint? saveRtFbp,
        bool saveRtOnStateTransition,
        string[]? dumpVramRegionSpecs,
        bool dumpFbpBuffers,
        bool dumpVertices,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var presentation = CliHelp.Use(CliHelp.Catalog);

        if (!File.Exists(input) && !Directory.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.MissingInput",
                Markup.Escape(input)));
            return 1;
        }

        var dumpVramRegions = ParseDumpVramRegionSpecs(dumpVramRegionSpecs);
        var files = CollectFiles(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.NoDumps"));
            return 0;
        }

        if (pngPath != null && files.Count > 1)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.PngSingleInput"));
            return 1;
        }

        if (maxDumps is <= 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.PositiveMaximum"));
            return 1;
        }

        if (!probeFbp.HasValue && probeX.HasValue != probeY.HasValue)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.ProbePair"));
            return 1;
        }

        if ((probeX.HasValue || probeY.HasValue || probeFbp.HasValue || probeOut != null) && files.Count > 1)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.ProbeSingleInput"));
            return 1;
        }

        if (maxDumps.HasValue)
        {
            files = files.Take(maxDumps.Value).ToList();
        }

        var duplicateStems = FindDuplicateOutputStems(files);
        cancellationToken.ThrowIfCancellationRequested();
        if (duplicateStems.Length > 0)
        {
            foreach (var stem in duplicateStems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.DuplicateStem",
                    Markup.Escape(stem)));
            }

            return 1;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(output);
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.Found",
            files.Count));

        var failed = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var report = GsDumpAuditRunner.Run(
                    file,
                    output,
                    new GsDumpAuditOptions
                    {
                        PngPath = pngPath,
                        TexturePath = texPath,
                        JsonOnly = jsonOnly,
                        Verbose = verbose,
                        ProbeX = probeX,
                        ProbeY = probeY,
                        ProbeFbp = probeFbp,
                        ProbeOutputPath = probeOut,
                        MaxVsync = maxVsync,
                        SaveRtDir = saveRtDir,
                        SaveRtStart = saveRtStart ?? 0,
                        SaveRtCount = saveRtCount,
                        SaveRtFbp = saveRtFbp,
                        SaveRtOnStateTransition = saveRtOnStateTransition,
                        DumpVramRegions = dumpVramRegions,
                        DumpFbpBuffers = dumpFbpBuffers,
                        DumpVertices = dumpVertices
                    });

                cancellationToken.ThrowIfCancellationRequested();
                PrintSummary(file, report, verbose);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                AnsiConsole.MarkupLine(
                    $"  [red]fail[/] {Markup.Escape(Path.GetFileName(file))}: {Markup.Escape(ex.Message)}");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (failed == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.Complete",
                files.Count, Markup.Escape(output)));
            return 0;
        }

        AnsiConsole.MarkupLine(
            CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.PartialComplete",
                files.Count - failed,
                failed,
                Markup.Escape(output)));
        return 1;
    }

    private static List<string> CollectFiles(string input)
    {
        if (File.Exists(input))
        {
            return IsRawGs(input) ? [input] : [];
        }

        if (!Directory.Exists(input))
        {
            return [];
        }

        return SelectCandidatePaths(
                Directory.EnumerateFiles(input, "*", SearchOption.TopDirectoryOnly))
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static path => path, StringComparer.Ordinal)
            .ToList();
    }

    internal static string[] SelectCandidatePaths(IEnumerable<string> paths)
    {
        return paths
            .Where(IsRawGs)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    internal static string[] FindDuplicateOutputStems(IEnumerable<string> paths)
    {
        return paths
            .GroupBy(
                static path => Path.GetFileNameWithoutExtension(path),
                StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static path => path, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsRawGs(string path)
    {
        return path.EndsWith(".gs", StringComparison.OrdinalIgnoreCase) &&
               !path.EndsWith(".gs.xz", StringComparison.OrdinalIgnoreCase) &&
               !path.EndsWith(".gs.zst", StringComparison.OrdinalIgnoreCase);
    }

    private static void PrintSummary(string file, GsDumpAuditReport report, bool verbose)
    {
        var diff = report.PixelDiff;
        var directDiff = report.DirectPixelDiff;
        var texture = report.TextureCorrelation;
        var unsupported = report.Render.UnsupportedStates.Values.Sum();
        var diffText = diff == null
            ? "no PNG"
            : $"MAE={diff.MeanAbsoluteError:F2}, RMSE={diff.RootMeanSquareError:F2}, max={diff.MaxChannelDifference}";
        var directDiffText = directDiff == null
            ? null
            : $"direct MAE={directDiff.MeanAbsoluteError:F2}, RMSE={directDiff.RootMeanSquareError:F2}";
        var texText = texture == null
            ? "no TEX correlation"
            : $"{texture.ResolvedTex0:N0}/{texture.UniqueRuntimeTex0:N0} TEX0 resolved";

        AnsiConsole.MarkupLine(
            $"  [green]ok[/] {Markup.Escape(Path.GetFileName(file))}: " +
            $"{report.PacketCount:N0} packets, {report.Gif.XyzWriteCount:N0} XYZ, " +
            $"{report.Render.TrianglesDrawn:N0} tris, {report.Render.PointsDrawn:N0} pts, {report.Gif.UniqueTex0Count:N0} TEX0, " +
            $"unsupported={unsupported:N0}, {Markup.Escape(diffText)}, {Markup.Escape(texText)}");
        if (directDiffText != null)
        {
            AnsiConsole.MarkupLine($"    {Markup.Escape(directDiffText)}");
        }

        if (!verbose)
        {
            return;
        }

        foreach (var row in report.Gif.TopTex0ByXyz.Take(5))
        {
            AnsiConsole.MarkupLine(
                $"    TEX0 {Markup.Escape(row.Tex0)} PSM=0x{row.Psm:X2} {row.Width}x{row.Height} XYZ={row.XyzWrites:N0}");
        }

        if (report.Render.UnsupportedStates.Count > 0)
        {
            var top = string.Join(", ", report.Render.UnsupportedStates
                .OrderByDescending(static kv => kv.Value)
                .Take(5)
                .Select(static kv => $"{kv.Key}:{kv.Value:N0}"));
            AnsiConsole.MarkupLine($"    unsupported: {Markup.Escape(top)}");
        }

        if (report.Render.PresentedFramebufferKey != null)
        {
            AnsiConsole.MarkupLine(
                $"    display: {Markup.Escape(report.Render.PresentedFramebufferKey)} " +
                $"{report.Render.PresentedFramebufferWidth}x{report.Render.PresentedFramebufferHeight}, " +
                $"nonblack={report.Render.PresentedFramebufferNonBlackPixels:N0}");
        }

        if (report.Render is { PresentationFitApplied: true, PresentationReferenceBounds: not null })
        {
            var bounds = report.Render.PresentationReferenceBounds;
            AnsiConsole.MarkupLine(
                $"    presentation fit: x={bounds.X}, y={bounds.Y}, " +
                $"{bounds.Width}x{bounds.Height}");
        }

        if (report.Render.DepthRejectedPixels > 0 || report.Render.AlphaFailedPixels > 0)
        {
            AnsiConsole.MarkupLine(
                $"    tests: depth-reject={report.Render.DepthRejectedPixels:N0}, " +
                $"alpha-fail={report.Render.AlphaFailedPixels:N0} " +
                $"(fb-only={report.Render.AlphaFailFramebufferOnlyPixels:N0}, " +
                $"zb-only={report.Render.AlphaFailZBufferOnlyPixels:N0}, " +
                $"rgb-only={report.Render.AlphaFailRgbOnlyPixels:N0})");
        }

        if (report.Render.FixedTexturePixels > 0 || report.Render.PerspectiveTexturePixels > 0)
        {
            AnsiConsole.MarkupLine(
                $"    texture coords: fixed={report.Render.FixedTexturePixels:N0}px, " +
                $"stq={report.Render.PerspectiveTexturePixels:N0}px");
        }

        if (report.Render.MissingTextureDraws.Count > 0)
        {
            var top = report.Render.MissingTextureDraws[0];
            AnsiConsole.MarkupLine(
                $"    top missing texture: {Markup.Escape(top.Tex0)} PSM=0x{top.Psm:X2} " +
                $"{top.Width}x{top.Height} draws={top.Draws:N0} target={Markup.Escape(top.FramebufferKey)}");
        }

        if (report.Render.AlphaFailureDraws.Count > 0)
        {
            var top = report.Render.AlphaFailureDraws[0];
            var bounds = top.Bounds == null
                ? ""
                : $" bounds={top.Bounds.X},{top.Bounds.Y} {top.Bounds.Width}x{top.Bounds.Height}";
            AnsiConsole.MarkupLine(
                $"    top alpha reject: {Markup.Escape(top.Tex0)} PSM=0x{top.Psm:X2} " +
                $"{top.Width}x{top.Height} {top.FailMode} pixels={top.Pixels:N0}" +
                $"{Markup.Escape(bounds)}");
        }

        if (report.Render.FramebufferSnapshots.Count > 0)
        {
            AnsiConsole.MarkupLine($"    framebuffer snapshots: {report.Render.FramebufferSnapshots.Count:N0} pngs");
        }

        if (report.Render.FramebufferTargets.Count > 0)
        {
            var top = string.Join(", ", report.Render.FramebufferTargets
                .OrderByDescending(static kv => kv.Value.PixelsWritten)
                .Take(5)
                .Select(static kv => $"{kv.Key}:{kv.Value.PixelsWritten:N0}px/{kv.Value.Draws:N0}draw"));
            AnsiConsole.MarkupLine($"    framebuffer writes: {Markup.Escape(top)}");
        }
    }

    /// <summary>
    ///     Parse one or more "TBP:FBW:PSM:W:H" specs into typed tuples consumed by the
    ///     end-of-frame VRAM dump sink. Returns null when no specs are supplied so the
    ///     interpreter skips the dump pass entirely.
    /// </summary>
    private static List<(uint Tbp, uint Fbw, uint Psm, int Width, int Height)>? ParseDumpVramRegionSpecs(
        string[]? specs)
    {
        if (specs == null || specs.Length == 0)
        {
            return null;
        }

        var list = new List<(uint, uint, uint, int, int)>(specs.Length);
        foreach (var spec in specs)
        {
            var parts = spec.Split(':');
            if (parts.Length != 5)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.VramRegionFormat",
                    Markup.Escape(spec)));
                continue;
            }

            if (!TryParseUInt(parts[0], out var tbp) || !TryParseUInt(parts[1], out var fbw) ||
                !TryParseUInt(parts[2], out var psm) || !int.TryParse(parts[3], out var w) ||
                !int.TryParse(parts[4], out var h))
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Inspection.GsDump.VramRegionNumbers",
                    Markup.Escape(spec)));
                continue;
            }

            list.Add((tbp, fbw, psm, w, h));
        }

        return list.Count == 0 ? null : list;
    }

    private static bool TryParseUInt(string s, out uint value)
    {
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(s.AsSpan(2), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out value);
        }

        return uint.TryParse(s, out value);
    }
}
