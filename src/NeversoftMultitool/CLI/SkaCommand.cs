using System.CommandLine;
using System.Diagnostics;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

public static class SkaCommand
{
    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.SkaCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.SkaCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.SkaCommand.Create.verboseOption.Help")
        };
        var skelOption = new Option<string?>("--ske")
        {
            Description =
                CliHelp.Get("CLI.Help.SkaCommand.Create.skelOption.Help")
        };
        var animationSkelOption = new Option<string?>("--animation-ske")
        {
            Description =
                CliHelp.Get("CLI.Help.SkaCommand.Create.animationSkelOption.Help")
        };
        var skinOption = new Option<string?>("--skin")
        {
            Description =
                CliHelp.Get("CLI.Help.SkaCommand.Create.skinOption.Help")
        };
        var texOption = new Option<string?>("--tex")
        {
            Description = CliHelp.Get("CLI.Help.SkaCommand.Create.texOption.Help")
        };
        var sknOption = new Option<string?>("--skn")
        {
            Description = CliHelp.Get("CLI.Help.SkaCommand.Create.sknOption.Help")
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("ska", CliHelp.Get("CLI.Help.SkaCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(verboseOption);
        command.Options.Add(skelOption);
        command.Options.Add(animationSkelOption);
        command.Options.Add(skinOption);
        command.Options.Add(texOption);
        command.Options.Add(sknOption);
        command.Options.Add(formatOption);
        command.Options.Add(blenderHelperOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption)!;
            var verbose = parseResult.GetValue(verboseOption);
            var skePath = parseResult.GetValue(skelOption);
            var animationSkePath = parseResult.GetValue(animationSkelOption);
            var skinPath = parseResult.GetValue(skinOption);
            var texPath = parseResult.GetValue(texOption);
            var sknPath = parseResult.GetValue(sknOption);
            if (!MeshExportCliOptions.ValidateFormat(parseResult.GetValue(formatOption), out var format))
            {
                return Task.FromResult(1);
            }

            var blenderHelperPath = parseResult.GetValue(blenderHelperOption);

            return Task.FromResult(Execute(
                input, output, verbose, skePath, skinPath, texPath, sknPath, animationSkePath,
                format, blenderHelperPath, cancellationToken));
        });

        return command;
    }

    internal static int Execute(string input, string output, bool verbose, string? skePath,
        string? skinPath, string? texPath, string? sknPath, string? animationSkePath = null,
        MeshOutputFormat format = MeshOutputFormat.Glb, string? blenderHelperPath = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (animationSkePath != null && skePath == null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.ErrorAnimationSkeRequiresSkeAs"));
            return 1;
        }

        if (animationSkePath != null && sknPath != null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.ErrorAnimationSkeCannotBeCombined"));
            return 1;
        }

        // Load skeleton if provided (enables 3D animation export).
        Ps2Skeleton? skeleton = null;
        if (skePath != null)
        {
            skeleton = LoadSkeleton(skePath);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.Ska.LoadedSkeletonBonesFrom",
                skeleton.Bones.Length,
                Markup.Escape(Path.GetFileName(skePath))));
        }

        SkaQbKeyBoneMap? qbKeyBoneMap = null;
        if (animationSkePath != null)
        {
            var animationSkeleton = LoadSkeleton(animationSkePath);
            qbKeyBoneMap = SkaQbKeyBoneMap.Create(animationSkeleton, skeleton!);
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.Ska.LoadedAnimationSkeletonBonesFromExact",
                animationSkeleton.Bones.Length,
                Markup.Escape(Path.GetFileName(animationSkePath)),
                qbKeyBoneMap.MappedBoneCount,
                qbKeyBoneMap.SourceBoneCount - qbKeyBoneMap.MappedBoneCount));
        }

        // Load skin mesh if provided (enables combined mesh+animation export)
        Ps2Scene? skinScene = null;
        var isThawXenSkin = false;
        var isLaterXenSkin = false;
        var isLaterPs3Skin = false;
        var sourceRigIsExactLaterXen = false;
        var sourceRigIsExactLaterPs3 = false;
        if (skinPath != null && skeleton != null)
        {
            var skinData = File.ReadAllBytes(skinPath);
            NextGenSceneAssetRoute? nextGenRoute = null;
            if (NextGenSceneFile.IsNextGenScene(skinData))
            {
                nextGenRoute = NextGenSceneAssetRouter.Parse(
                    Path.GetFileName(skinPath),
                    skinData,
                    new FileSystemAssetSource(skinPath));
                isThawXenSkin = nextGenRoute.IsExactThawXenSkin;
                isLaterXenSkin = nextGenRoute.IsExactLaterXenSkin;
                isLaterPs3Skin = nextGenRoute.IsExactLaterPs3Skin;
            }

            var isExactNextGenSkin = isThawXenSkin || isLaterXenSkin || isLaterPs3Skin;
            int meshCount;
            if (isExactNextGenSkin)
            {
                var skeletonName = Path.GetFileName(skePath!);
                var skeletonData = File.ReadAllBytes(skePath!);
                var targetRigMatches = (isThawXenSkin, isLaterXenSkin) switch
                {
                    (true, _) => SkeletonAssetLoader.IsExactThawXenMeshSkeleton(skeletonName, skeletonData),
                    (_, true) => SkeletonAssetLoader.IsExactLaterXenMeshSkeleton(skeletonName, skeletonData),
                    _ => SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton(skeletonName, skeletonData)
                };
                if (!targetRigMatches)
                {
                    throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog, "CLI.Console.Ska.AnExactNativeXbox360PS3"));
                }

                if (isLaterXenSkin || isLaterPs3Skin)
                {
                    if (animationSkePath == null)
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.ErrorALaterNativeSkinUsing"));
                        return 1;
                    }

                    var animationSkeletonName = Path.GetFileName(animationSkePath);
                    var animationSkeletonData = File.ReadAllBytes(animationSkePath);
                    sourceRigIsExactLaterXen =
                        SkeletonAssetLoader.IsExactLaterXenMeshSkeleton(
                            animationSkeletonName, animationSkeletonData);
                    sourceRigIsExactLaterPs3 =
                        SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton(
                            animationSkeletonName, animationSkeletonData);
                    var sourceRigMatches = isLaterXenSkin
                        ? sourceRigIsExactLaterXen && !sourceRigIsExactLaterPs3
                        : sourceRigIsExactLaterPs3 && !sourceRigIsExactLaterXen;
                    if (!sourceRigMatches)
                    {
                        throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog, "CLI.Console.Ska.ALaterNativeTargetUsingProject2"));
                    }

                    if (qbKeyBoneMap == null
                        || qbKeyBoneMap.MappedBoneCount != qbKeyBoneMap.SourceBoneCount)
                    {
                        throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog, "CLI.Console.Ska.ALaterNativeTargetUsingProject"));
                    }
                }

                meshCount = nextGenRoute!.Scene.Sectors.Sum(static sector => sector.Meshes.Length);
            }
            else
            {
                if (nextGenRoute != null)
                {
                    throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog, "CLI.Console.Ska.TheSelectedNextGenerationSceneDid"));
                }

                var skeletonName = Path.GetFileName(skePath!);
                if (!SkeletonAssetLoader.IsExplicitMeshSkeletonFileName(skeletonName))
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.ErrorALegacySkinCannotUse"));
                    return 1;
                }

                skinScene = Ps2SceneFile.Parse(skinData);
                meshCount = skinScene.MeshGroups.Sum(static group => group.Meshes.Count);
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.Ska.LoadedSkinMeshesFrom",
                meshCount,
                Markup.Escape(Path.GetFileName(skinPath))));
        }

        // Load THPS3 RW DFF .SKN (has embedded skeleton + skinned mesh in one file).
        // Texture discovery happens inside MeshModelParser when the parser is invoked
        // per-animation; this block just emits the informational summary up-front.
        RwDffClump? rwClump = null;
        if (sknPath != null)
        {
            var sknData = File.ReadAllBytes(sknPath);
            rwClump = RwDffFile.Parse(sknData);
            var rwBoneCount = rwClump.Atomics
                .Select(a => a.SkinData?.NumBones ?? 0)
                .DefaultIfEmpty(0)
                .Max();
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.Ska.LoadedRWDFFGeometriesBonesFrom",
                rwClump.Geometries.Length,
                rwBoneCount,
                Markup.Escape(Path.GetFileName(sknPath))));
        }

        // Texture summary (the per-anim parser handles actual embedding).
        if (texPath != null)
        {
            var textureCache = Ps2TextureLoader.BuildTextureCache([], texPath, verbose);
            if (textureCache.Count > 0)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.Ska.LoadedTexturesFrom",
                    textureCache.Count,
                    Markup.Escape(Path.GetFileName(texPath))));
            }
        }

        List<string> files;
        string? inputDirectoryRoot = null;

        if (File.Exists(input))
        {
            files = [input];
        }
        else if (Directory.Exists(input))
        {
            inputDirectoryRoot = Path.GetFullPath(input);
            files = Directory.GetFiles(inputDirectoryRoot, "*", SearchOption.AllDirectories)
                .Where(AnimationDiscovery.IsAnimFileName)
                .ToList();
        }
        else
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.InputPathDoesNotExist"));
            return 1;
        }

        if (files.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.NoSKAFilesFound"));
            return 0;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.FoundSKAFiles", files.Count));

        // Repeated animation names are common across build revisions and
        // character directories. Preserve the historical flat layout for
        // unique names, but mirror source directories for colliding outputs.
        var outputPlan = MeshOutputPathPlanner.Plan(files, GetOutputStem, inputDirectoryRoot);

        // THPS4 V1 skeletons have no bind-pose data in the .ske file — the engine
        // loaded it from a "default animation" per archetype. Try to find + apply it.
        if (skeleton is { Version: 1 } && skePath != null)
        {
            var defaultSkaPath = FindDefaultPoseFile(skePath, files[0]);
            if (defaultSkaPath != null)
            {
                var defaultData = File.ReadAllBytes(defaultSkaPath);
                if (SkaFile.IsSkaFile(defaultData))
                {
                    var table = FindCompressTable(defaultSkaPath);
                    var defaultAnim = Thps4PcDatAnimationFile.IsCandidateFileName(defaultSkaPath)
                        ? Thps4PcDatAnimationFile.ParseExact(defaultData, table)
                        : SkaFile.Parse(defaultData, table);
                    if (!IsUsableDefaultPose(defaultAnim))
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.FoundDefaultAnimButItIs",
                            Markup.Escape(Path.GetFileName(defaultSkaPath))));
                    }
                    else if (defaultAnim.BoneTracks.Length == skeleton.Bones.Length)
                    {
                        skeleton = Ps2SkeletonDefaultPose.EnrichWithDefaultPose(skeleton, defaultAnim);
                        var relPath = Path.Combine(
                            Path.GetFileName(Path.GetDirectoryName(defaultSkaPath)) ?? string.Empty,
                            Path.GetFileName(defaultSkaPath));
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.EnrichedV1SkeletonBindPoseFrom",
                            Markup.Escape(relPath)));
                    }
                    else
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.FoundDefaultAnimButBoneCounts",
                            Markup.Escape(Path.GetFileName(defaultSkaPath)),
                            defaultAnim.BoneTracks.Length,
                            skeleton.Bones.Length));
                    }
                }
            }
            else
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.V1SkeletonWithNoDefaultAnimation"));
            }
        }

        var sw = Stopwatch.StartNew();
        var success = 0;
        var failed = 0;
        var totalBones = 0;
        var totalQKeys = 0;
        var totalTKeys = 0;
        var totalCustomKeys = 0;

        foreach (var planned in outputPlan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var file = planned.File;
            var plannedOutput = Path.Combine(output, planned.Subdirectory);

            try
            {
                var data = File.ReadAllBytes(file);
                if (!SkaFile.IsSkaFile(data))
                {
                    if (verbose)
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.NotAValidSKAFile",
                            Markup.Escape(Path.GetFileName(file))));
                    }

                    failed++;
                    continue;
                }

                var compressTable = FindCompressTable(file);
                var anim = Thps4PcDatAnimationFile.IsCandidateFileName(file)
                    ? Thps4PcDatAnimationFile.ParseExact(data, compressTable)
                    : SkaFile.Parse(data, compressTable);
                success++;

                var boneCount = anim.BoneTracks.Length;
                var qCount = anim.BoneTracks.Sum(t => t.RotationKeys.Length);
                var tCount = anim.BoneTracks.Sum(t => t.TranslationKeys.Length);
                var customCount = anim.CustomKeys.Length;
                totalBones += boneCount;
                totalQKeys += qCount;
                totalTKeys += tCount;
                totalCustomKeys += customCount;

                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        $"  [green]{Markup.Escape(Path.GetFileName(file))}[/]: " +
                        $"v={anim.Version} bones={boneCount} " +
                        $"Q={qCount} T={tCount} custom={customCount} dur={anim.Duration:F2}s " +
                        $"flags=0x{anim.Flags:X8}");
                }

                var stem = planned.Stem;

                if (customCount > 0)
                {
                    var customKeyPath = GetCustomKeyOutputPath(
                        output, file, inputDirectoryRoot, stem);
                    SkaCustomKeyJsonExporter.Write(customKeyPath, file, anim);
                    if (verbose)
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.CustomEvents",
                            Markup.Escape(customKeyPath),
                            customCount));
                    }
                }

                if (anim.IsIntermediateFormat)
                {
                    // Authoring CUT masters carry an embedded checksum/name
                    // hierarchy but no proven neutral pose. Keep this path
                    // inspection-only even when --ske/--skin was supplied.
                    var inspectionPath = GetCustomKeyOutputPath(
                        output, file, inputDirectoryRoot, stem);
                    SkaIntermediateJsonExporter.Write(inspectionPath, file, anim);
                    if (verbose)
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.IntermediateAuthoringKeysNo3DExport",
                            Markup.Escape(inspectionPath)));
                    }

                    continue;
                }

                if (qbKeyBoneMap != null && boneCount != qbKeyBoneMap.SourceBoneCount)
                {
                    throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog,
                        "CLI.Console.Ska.SKAHasTracksButAnimationSke",
                        boneCount,
                        qbKeyBoneMap.SourceBoneCount));
                }

                // THPS3 path: RW DFF .SKN as skeleton + mesh source.
                if (rwClump != null && sknPath != null)
                {
                    var result = ExportRwDffAnimated(
                        sknPath, stem, anim, plannedOutput, texPath, format, blenderHelperPath,
                        cancellationToken);
                    if (verbose)
                    {
                        if (result.Triangles > 0)
                        {
                            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                                "CLI.Console.Ska.RWSkinnedTriangles",
                                FormatOutputPaths(result),
                                result.Triangles));
                        }
                        else
                        {
                            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.SkippedBoneCountOrClumpNot"));
                        }
                    }
                }
                else if (skeleton != null &&
                         (qbKeyBoneMap != null || boneCount == skeleton.Bones.Length) && skinPath != null &&
                         (skinScene != null || isThawXenSkin || isLaterXenSkin || isLaterPs3Skin))
                {
                    // Combined mesh + animation via the unified pipeline.
                    var meshResult = ExportSkinAnimated(
                        skinPath, stem, anim, skeleton, plannedOutput, texPath, qbKeyBoneMap,
                        isThawXenSkin, isLaterXenSkin, isLaterPs3Skin,
                        sourceRigIsExactLaterXen, sourceRigIsExactLaterPs3,
                        Path.GetFileName(skePath!),
                        animationSkePath is null ? null : Path.GetFileName(animationSkePath),
                        format, blenderHelperPath,
                        cancellationToken);
                    if (verbose)
                    {
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.SkinnedTriangles",
                            FormatOutputPaths(meshResult),
                            meshResult.Triangles));
                    }
                }
                else if (skeleton != null &&
                         (qbKeyBoneMap != null || boneCount == skeleton.Bones.Length))
                {
                    // Skeleton-only animation: build an IR document with no meshes.
                    var document = SkaModelDocumentBuilder.BuildSkeletonOnly(
                        skeleton, [(stem, anim)], stem, qbKeyBoneMap);
                    var result = ExportDocument(
                        document, plannedOutput, stem, format, blenderHelperPath, cancellationToken);
                    if (verbose)
                    {
                        var channelCount = document.Animations.Sum(a => a.Channels.Count);
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.Channels",
                            FormatOutputPaths(result),
                            channelCount));
                    }
                }
                else if (skeleton == null && anim is { IsThawFormat: true, IsPlatformFormat: true } && boneCount > 0)
                {
                    // THAW cutscene camera/object master (hi-res keys): no
                    // skeleton file exists for these, so synthesize a flat rig.
                    // Object tracks may carry QbKey names; camera tracks use a
                    // deterministic checksum/index fallback when they do not.
                    var rig = BuildThawObjectRig(anim);
                    var document = SkaModelDocumentBuilder.BuildSkeletonOnly(rig, [(stem, anim)], stem);
                    var result = ExportDocument(
                        document, plannedOutput, stem, format, blenderHelperPath, cancellationToken);
                    if (verbose)
                    {
                        var channelCount = document.Animations.Sum(a => a.Channels.Count);
                        var kind = anim.IsCameraData ? CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.Camera") : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.Object");
                        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                            "CLI.Console.Ska.RigChannels",
                            FormatOutputPaths(result),
                            kind,
                            channelCount));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException &&
                                       !MeshExportCliOptions.HasPendingRetirement(ex))
            {
                failed++;
                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        $"  [red]{Markup.Escape(Path.GetFileName(file))}: " +
                        $"{Markup.Escape(ex.Message)}[/]");
                }
            }
        }

        sw.Stop();

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Ska.ParsedAnimationsFailedInS",
            success,
            failed,
            sw.Elapsed.TotalSeconds));
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.Ska.TotalRotationKeysTranslationKeysCustom",
            totalQKeys,
            totalTKeys,
            totalCustomKeys,
            totalBones));

        return failed > 0 ? 1 : 0;
    }

    /// <summary>
    ///     Strip both the platform suffix and SKA extension when present, so
    ///     <c>foo.ska</c>, <c>foo.ska.ps2</c> and <c>foo.ska.ngc</c> all share the output stem foo.
    /// </summary>
    internal static string GetOutputStem(string file)
    {
        var fileName = Path.GetFileName(file);
        string stem;
        if (Thps4PcDatAnimationFile.IsCandidateFileName(fileName))
        {
            stem = fileName[..^Thps4PcDatAnimationFile.Suffix.Length];
        }
        else
        {
            var suffix = AnimationDiscovery.GetSkaSuffix(fileName);
            stem = suffix == null
                ? Path.GetFileNameWithoutExtension(fileName)
                : fileName[..^suffix.Length];
        }

        return string.IsNullOrWhiteSpace(stem) || stem is "." or ".."
            ? "animation"
            : stem;
    }

    internal static string GetCustomKeyOutputName(string file)
    {
        return GetOutputStem(file) + ".ska.json";
    }

    internal static bool IsUsableDefaultPose(SkaAnimation animation)
    {
        return !animation.IsIntermediateFormat;
    }

    internal static Ps2Skeleton LoadSkeleton(string path)
    {
        return SkeletonAssetLoader.Parse(Path.GetFileName(path), File.ReadAllBytes(path));
    }

    /// <summary>
    ///     Keep directory-mode sidecars under their input-relative directory so
    ///     repeated names such as CAM_0.ska.ngc cannot overwrite one another.
    ///     Single-file mode intentionally retains the flat output name.
    /// </summary>
    internal static string GetCustomKeyOutputPath(
        string outputDirectory,
        string file,
        string? inputDirectoryRoot,
        string? outputStem = null)
    {
        var outputRoot = Path.GetFullPath(outputDirectory);
        var relativeOutput = outputStem == null
            ? GetCustomKeyOutputName(file)
            : outputStem + ".ska.json";

        if (inputDirectoryRoot != null)
        {
            var inputRoot = Path.GetFullPath(inputDirectoryRoot);
            var relativeInput = Path.GetRelativePath(inputRoot, Path.GetFullPath(file));
            if (Path.IsPathRooted(relativeInput) ||
                relativeInput.Equals("..", StringComparison.Ordinal) ||
                relativeInput.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                relativeInput.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
            {
                throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog,
                    "CLI.Console.Ska.SKASidecarInputIsOutsideDirectory",
                    file,
                    inputDirectoryRoot));
            }

            relativeOutput = Path.Combine(
                Path.GetDirectoryName(relativeInput) ?? string.Empty,
                relativeOutput);
        }

        var outputPath = Path.GetFullPath(Path.Combine(outputRoot, relativeOutput));
        var outputRootPrefix = Path.EndsInDirectorySeparator(outputRoot)
            ? outputRoot
            : outputRoot + Path.DirectorySeparatorChar;
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!outputPath.StartsWith(outputRootPrefix, pathComparison))
        {
            throw new InvalidDataException(CliHelp.Format(CliHelp.Catalog,
                "CLI.Console.Ska.SKASidecarPathEscapesOutputDirectory",
                outputPath,
                outputDirectory));
        }

        return outputPath;
    }

    // THPS4 V1 skeletons (pre-2003) stored no bind pose in the .ske file; the engine
    // instead loaded a single-frame "default animation" per skeleton archetype
    // (e.g. pre/anims/anims/skater_basics/Default.ska.ps2 or the Windows
    // data/anims/skater_basics/defaultska.dat) and used
    // its frame-0 rotations+translations as the bind. THUG source deprecated this and
    // moved neutral poses into .ske V2 (see Gfx/Skeleton.cpp:1147-1152).
    //
    // Defaults are scattered across level-specific subfolders (pre/Alc/, pre/zoo/,
    // pre/cnv/, pre/hof/, pre/jnk/, pre/lon/, pre/sf2/, etc.) — the archetype
    // directory name matches the skeleton filename stem, with one exception: the
    // human 50-bone rig (skeletons/human.ske, Ped_F.ske, Ped_M.ske) maps to
    // archetype "skater_basics".
    //
    // Strategy: recursively search the paths' nearest shared directory. This
    // contains sibling model/animation trees without accidentally walking an
    // entire user profile or filesystem when a default is absent.
    internal static string? FindDefaultPoseFile(string skeletonPath, string anySkaFilePath)
    {
        var archetype = DeriveArchetypeName(skeletonPath);
        if (archetype == null)
        {
            return null;
        }

        var fullSkeletonPath = Path.GetFullPath(skeletonPath);
        var fullAnimationPath = Path.GetFullPath(anySkaFilePath);
        var commonDirectory = FindCommonDirectory(fullSkeletonPath, fullAnimationPath);
        var searchRoots = new List<string>();
        if (commonDirectory != null &&
            !commonDirectory.Equals(Path.GetPathRoot(commonDirectory), PathComparison))
        {
            searchRoots.Add(commonDirectory);
        }
        else
        {
            // Unrelated paths on the same volume share only its root. Keep that
            // degenerate case local to each input rather than recursively
            // enumerating the whole volume.
            AddContainingDirectory(fullSkeletonPath, searchRoots);
            AddContainingDirectory(fullAnimationPath, searchRoots);
        }

        foreach (var root in searchRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                var directCandidate = FindDefaultPoseAtKnownLocation(root, archetype);
                if (directCandidate != null)
                {
                    return directCandidate;
                }

                foreach (var candidate in EnumerateDefaultPoseCandidates(root))
                {
                    var parentName = Path.GetFileName(Path.GetDirectoryName(candidate) ?? "");
                    if (string.Equals(parentName, archetype, StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                // Skip directories we can't read.
            }
        }

        return null;
    }

    private static string? FindDefaultPoseAtKnownLocation(string root, string archetype)
    {
        ReadOnlySpan<string> animationDirectories =
        [
            "anims", "anims/anims", "Bits/anims", "bits/anims",
            "data/anims", "DATA/ANIMS", "pre/anims", "pre/anims/anims",
            "pre/Bits/anims", "pre/bits/anims", "Pre/Bits/anims"
        ];
        ReadOnlySpan<string> fileNames = ["defaultska.dat", "Default.ska.ps2", "default.ska.ps2"];

        foreach (var animationDirectory in animationDirectories)
        {
            foreach (var fileName in fileNames)
            {
                var candidate = Path.Combine(root, animationDirectory, archetype, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateDefaultPoseCandidates(string root)
    {
        // Walk each build tree once, then apply an exact case-insensitive name
        // gate to the small set of SKA-looking candidates.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        foreach (var candidate in Directory.EnumerateFiles(root, "*ska*", options))
        {
            var name = Path.GetFileName(candidate);
            if (name.Equals("default.ska.ps2", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("defaultska.dat", StringComparison.OrdinalIgnoreCase))
            {
                yield return candidate;
            }
        }
    }

    private static string? DeriveArchetypeName(string skeletonPath)
    {
        var stem = Path.GetFileNameWithoutExtension(skeletonPath);
        if (string.IsNullOrEmpty(stem))
        {
            return null;
        }

        // The 50-bone human skeleton is shipped under several names (human, Ped_F, Ped_M, etc.)
        // all pointing to byte-identical .ske data. Its default anim lives under "skater_basics".
        if (stem.Equals("human", StringComparison.OrdinalIgnoreCase) ||
            stem.StartsWith("ped_", StringComparison.OrdinalIgnoreCase))
        {
            return "skater_basics";
        }

        return stem;
    }

    private static string? FindCommonDirectory(string firstPath, string secondPath)
    {
        var secondAncestors = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        for (var directory = Path.GetDirectoryName(secondPath);
             !string.IsNullOrEmpty(directory);
             directory = Path.GetDirectoryName(directory))
        {
            secondAncestors.Add(directory);
        }

        for (var directory = Path.GetDirectoryName(firstPath);
             !string.IsNullOrEmpty(directory);
             directory = Path.GetDirectoryName(directory))
        {
            if (secondAncestors.Contains(directory))
            {
                return directory;
            }
        }

        return null;
    }

    private static void AddContainingDirectory(string path, List<string> results)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory) &&
            !results.Contains(directory,
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
        {
            results.Add(directory);
        }
    }

    private static MeshExportResult ExportRwDffAnimated(
        string sknPath,
        string stem,
        SkaAnimation animation,
        string outputDirectory,
        string? texPath,
        MeshOutputFormat format,
        string? blenderHelperPath,
        CancellationToken cancellationToken)
    {
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(sknPath),
            FileName = Path.GetFileName(sknPath),
            OutputStem = stem,
            SourceKind = ModelSourceKind.RenderWareDff,
            TexturePath = texPath,
            SkaAnimations = [(stem, animation)]
        });

        return ExportDocument(
            document, outputDirectory, stem, format, blenderHelperPath, cancellationToken);
    }

    private static MeshExportResult ExportSkinAnimated(
        string skinPath,
        string stem,
        SkaAnimation animation,
        Ps2Skeleton skeleton,
        string outputDirectory,
        string? texPath,
        SkaQbKeyBoneMap? qbKeyBoneMap,
        bool isThawXenSkin,
        bool isLaterXenSkin,
        bool isLaterPs3Skin,
        bool sourceRigIsExactLaterXen,
        bool sourceRigIsExactLaterPs3,
        string skeletonSourceName,
        string? animationSkeletonSourceName,
        MeshOutputFormat format,
        string? blenderHelperPath,
        CancellationToken cancellationToken)
    {
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(skinPath),
            FileName = Path.GetFileName(skinPath),
            OutputStem = stem,
            SourceKind = isThawXenSkin || isLaterXenSkin || isLaterPs3Skin
                ? ModelSourceKind.XbxScene
                : ModelSourceKind.Ps2Scene,
            TexturePath = texPath,
            PreparedSkeleton = skeleton,
            PreparedSkeletonSourceName = skeletonSourceName,
            PreparedSkeletonIsExactThawXen = isThawXenSkin,
            PreparedSkeletonIsExactLaterXen = isLaterXenSkin,
            PreparedSkeletonIsExactLaterPs3 = isLaterPs3Skin,
            SkaSourceSkeletonSourceName = animationSkeletonSourceName,
            SkaSourceSkeletonIsExactLaterXen = sourceRigIsExactLaterXen,
            SkaSourceSkeletonIsExactLaterPs3 = sourceRigIsExactLaterPs3,
            SkaAnimations = [(stem, animation)],
            SkaQbKeyBoneMap = qbKeyBoneMap
        });

        return ExportDocument(
            document, outputDirectory, stem, format, blenderHelperPath, cancellationToken);
    }

    internal static MeshExportResult ExportDocument(
        ModelDocument document,
        string outputDirectory,
        string stem,
        MeshOutputFormat format = MeshOutputFormat.Glb,
        string? blenderHelperPath = null,
        CancellationToken cancellationToken = default)
    {
        return MeshExportCliOptions.ExecuteWithInputRetirement(() => ModelExportService.Export(document, new MeshExportRequest
        {
            OutputDirectory = outputDirectory,
            OutputStem = stem,
            Format = format,
            BlenderHelperPath = blenderHelperPath,
            CancellationToken = cancellationToken
        }));
    }

    private static string FormatOutputPaths(MeshExportResult result)
    {
        var paths = result.OutputPaths.Count == 0
            ? CliHelp.Format(CliHelp.Catalog, "CLI.Console.Ska.NoOutput")
            : string.Join(", ", result.OutputPaths.Select(Path.GetFileName));
        return Markup.Escape(paths);
    }

    /// <summary>
    ///     Flat identity rig for THAW cutscene camera/object master anims, whose
    ///     tracks target freestanding scene nodes rather than a skeleton. Node
    ///     names come from track QbKeys when bit24 supplies them (resolved via
    ///     the dbg dictionaries by the IR builder); unnamed camera tracks get a
    ///     deterministic index fallback.
    /// </summary>
    private static Ps2Skeleton BuildThawObjectRig(SkaAnimation anim)
    {
        var bones = new Ps2Bone[anim.BoneTracks.Length];
        for (var i = 0; i < bones.Length; i++)
        {
            bones[i] = new Ps2Bone
            {
                NameChecksum = anim.BoneTracks[i].BoneNameChecksum ?? (uint)i,
                ParentChecksum = 0,
                FlipChecksum = 0,
                ParentIndex = -1,
                LocalRotation = Quaternion.Identity,
                LocalTranslation = Vector3.Zero,
                InverseBindMatrix = Matrix4x4.Identity
            };
        }

        return new Ps2Skeleton { Version = 2, Flags = 0, Bones = bones };
    }

    /// <summary>
    ///     Finds and caches the build-level Q48/T48 pair used by compressed SKAs.
    ///     The core resolver is shared with archive-backed GUI discovery so both
    ///     routes use identical ownership and malformed-table behavior.
    /// </summary>
    internal static SkaCompressTable? FindCompressTable(string skaFilePath)
    {
        return SkaFileSystemCompressionTableResolver.TryResolve(skaFilePath);
    }
}
