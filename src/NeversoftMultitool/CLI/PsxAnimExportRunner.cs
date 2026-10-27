using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     The psx-anim-export pipeline: parse the character, probe/decode the
///     embedded and external animation banks, and export the animated GLB.
/// </summary>
internal static class PsxAnimExportRunner
{
    private static string FormatSkeletonMode(bool flatSkeleton, IReadOnlySet<int>? flatBoneFilter)
    {
        if (flatSkeleton)
        {
            return "flat";
        }

        if (flatBoneFilter is { Count: > 0 } filter)
        {
            return $"partial-flat({string.Join(",", filter.Order())})";
        }

        return "hier";
    }

    internal static int Run(
        string input, string? output, string? animSourcePath, int animIndex, string? animName,
        PsxAnimationOptions opts, MeshOutputFormat format, string? blenderHelper,
        bool flatSkeleton, IReadOnlySet<int>? flatBoneFilter, bool verbose,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(input))
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.PsxAnimExportRunner.ErrorFileNotFound",
                Markup.Escape(input)));
            return 1;
        }

        var inputSource = new FileSystemAssetSource(input);
        var data = File.ReadAllBytes(input);
        cancellationToken.ThrowIfCancellationRequested();
        var psxFile = PsxMeshFile.Parse(data);
        cancellationToken.ThrowIfCancellationRequested();
        if (psxFile == null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.ErrorPSXFileHasNoParseable"));
            return 1;
        }

        if (!psxFile.HasHierarchy)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.WarningPSXFileIsNotA"));
        }

        FileSystemAssetSource? externalSource = null;
        if (!string.IsNullOrWhiteSpace(animSourcePath))
        {
            if (!File.Exists(animSourcePath))
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.PsxAnimExportRunner.ErrorAnimationSourceNotFound",
                    Markup.Escape(animSourcePath)));
                return 1;
            }

            externalSource = new FileSystemAssetSource(animSourcePath);
        }

        var targetBoneCount = psxFile.Objects.Count;
        var embeddedBank = PsxAnimationBank.TryProbe(inputSource, data, targetBoneCount);
        cancellationToken.ThrowIfCancellationRequested();
        if ((embeddedBank == null || embeddedBank.AnimFile.Entries.Count == 0) && externalSource == null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.ErrorNoRecognizableAnimationTableIn"));
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(animName) && externalSource != null)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.WarningNameIsIgnoredWhenAnim"));
        }

        var banks =
            new List<(string Kind, string? Prefix, PsxAnimationBankInfo Bank, PsxAnimationBoneRemap? Remap,
                int[]? TranslationParents)>();
        if (embeddedBank != null)
        {
            var prefix = externalSource == null
                ? null
                : Path.GetFileNameWithoutExtension(input);
            banks.Add(("input", prefix, embeddedBank, null, null));
        }

        if (externalSource != null)
        {
            var externalBank = PsxAnimationBank.TryProbe(externalSource, targetBoneCount);
            cancellationToken.ThrowIfCancellationRequested();
            if (externalBank == null)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.PsxAnimExportRunner.ErrorNoRecognizableAnimationTableIn2",
                    Markup.Escape(animSourcePath!)));
                return 1;
            }

            if (!externalBank.MatchesTargetBoneCount)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.PsxAnimExportRunner.ErrorAnimationSourceHasBonesCharacter",
                    externalBank.BoneCount,
                    targetBoneCount,
                    Markup.Escape(animSourcePath!)));
                return 1;
            }

            var remap = PsxAnimationBoneMap.TryCreate(
                externalSource, inputSource, targetBoneCount, out var remapDiagnostic);
            cancellationToken.ThrowIfCancellationRequested();
            if (remap is { IsIdentity: false })
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.PsxAnimExportRunner.ExternalBoneRemapSourcePSHSlot",
                    remap.RemappedCount));
            }
            else if (verbose && remap == null && remapDiagnostic != null)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.PsxAnimExportRunner.ExternalBoneRemapNotApplied",
                    Markup.Escape(remapDiagnostic)));
            }

            var translationParents = PsxAnimationBank.TryBuildSourceParentIndices(
                externalBank.Source, targetBoneCount, remap);
            cancellationToken.ThrowIfCancellationRequested();
            if (verbose)
            {
                AnsiConsole.MarkupLine(translationParents != null ? CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.PsxAnimExportRunner.SourceHierarchyBankParentTableAttached") : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.SourceHierarchyUnavailableFor", Markup.Escape(externalBank.Source.DisplayName)));
            }

            banks.Add((
                "external",
                Path.GetFileNameWithoutExtension(externalSource.EntryName),
                externalBank,
                remap,
                translationParents));
        }

        // PSX slots are unnamed (anim_N); prefix them with the mesh stem so the
        // exported clips read as docock_anim_N, matching the GUI export path
        // (CharacterAnimationConverter.BuildPsx). Authored/--name'd and external
        // bank-prefixed names are left untouched by ForMesh.
        var meshStem = Path.GetFileNameWithoutExtension(input);
        var usedAnimNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var decoded = new List<PsxAnimationClip>();
        foreach (var (kind, prefix, bank, remap, translationParents) in banks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PrintBankSummary(kind, bank);

            var selected = PsxAnimationBank.ResolveSelections(
                bank.AnimFile,
                animIndex,
                externalSource == null ? animName : null,
                prefix,
                TrickNameLocator.ForBank(bank.Source, bank.AnimFile.Entries.Count));
            cancellationToken.ThrowIfCancellationRequested();
            if (selected.Count == 0)
            {
                continue;
            }

            var decodeResult = PsxAnimationBank.Decode(
                bank, targetBoneCount, selected, remap, opts.OneShot);
            cancellationToken.ThrowIfCancellationRequested();
            decoded.AddRange(decodeResult.Animations.Select(entry =>
                new PsxAnimationClip(
                    AnimationExportName.ForMesh(meshStem, entry.Name, usedAnimNames),
                    entry.Animation,
                    translationParents)));
            PrintDecodeDiagnostics(decodeResult.Diagnostics, verbose);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (decoded.Count == 0)
        {
            AnsiConsole.MarkupLine(animIndex >= 0 ? CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.PsxAnimExportRunner.ErrorAnimationIndexOutOfRange",
                animIndex) : CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.ErrorNoAnimationsDecodedSuccessfully"));
            return 1;
        }

        var outputPath = output ?? DeriveOutputPath(input);
        var outputDir = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrEmpty(outputDir))
        {
            outputDir = ".";
        }

        var outputStem = Path.GetFileNameWithoutExtension(outputPath);

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = inputSource,
            FileName = Path.GetFileName(input),
            OutputStem = outputStem,
            SourceKind = ModelSourceKind.Psx,
            PsxAnimationOptions = opts,
            PsxAnimationClips = decoded,
            PsxFlatSkeleton = flatSkeleton,
            PsxFlatBoneIndices = flatBoneFilter
        });
        cancellationToken.ThrowIfCancellationRequested();

        var result = MeshExportCliOptions.ExecuteWithInputRetirement(() => ModelExportService.Export(document, new MeshExportRequest
        {
            OutputDirectory = outputDir,
            OutputStem = outputStem,
            Format = format,
            BlenderHelperPath = blenderHelper,
            CancellationToken = cancellationToken
        }));
        cancellationToken.ThrowIfCancellationRequested();

        if (result.OutputPaths.Count == 0)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.ErrorAnimationExportProducedNoOutput"));
            return 1;
        }

        var emittedPaths = string.Join(", ", result.OutputPaths.Select(Path.GetFileName));
        string transStatus;
        if (opts.SkipTranslation)
        {
            transStatus = "off";
        }
        else if (opts.TranslationBoneFilter is { Count: > 0 } filter)
        {
            transStatus = $"filtered({string.Join(",", filter.Order())})";
        }
        else
        {
            transStatus = "on";
        }

        string transMode;
        if (opts.EngineWorldTranslation)
        {
            transMode = opts.AbsoluteTranslation ? "engine-world-absolute" : "engine-world-delta";
        }
        else
        {
            // The adapter auto-routes to the engine-world solve when a clip's
            // bank hierarchy differs from the character's, so "absolute" here
            // means "contract default", not "always local".
            transMode = opts.AbsoluteTranslation ? "absolute" : "delta";
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.PsxAnimExportRunner.WroteTrianglesAnimationsFpsComposeRot",
            Markup.Escape(emittedPaths),
            result.Triangles,
            decoded.Count,
            opts.Fps,
            opts.RotationCompose,
            (opts.SkipRotation ? "off" : "on"),
            transStatus,
            opts.TranslationDivisorScale,
            transMode,
            FormatSkeletonMode(flatSkeleton, flatBoneFilter),
            opts.RotationScale));

        cancellationToken.ThrowIfCancellationRequested();
        return 0;
    }

    private static void PrintBankSummary(string kind, PsxAnimationBankInfo bank)
    {
        AnsiConsole.MarkupLine(
            $"[bold]{Markup.Escape(kind)} layout:[/] {bank.AnimFile.Layout}  " +
            $"revision={bank.AnimFile.FormatRevision}  " +
            $"runtime={bank.AnimFile.MinimumRuntimeRevision}  " +
            $"numStreams={bank.AnimFile.NumStreamsDeclared}  " +
            $"recoverable={bank.AnimFile.Entries.Count}  bones={bank.BoneCount}");

        if (bank.AnimFile.Layout == PsxAnimLayoutVariant.DirectMatrix)
        {
            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.NoteV10x2ACharFilesStore"));
        }
    }

    private static void PrintDecodeDiagnostics(
        IReadOnlyList<PsxAnimationDecodeDiagnostic> diagnostics,
        bool verbose)
    {
        foreach (var diagnostic in diagnostics)
        {
            if (diagnostic.Succeeded)
            {
                if (verbose)
                {
                    AnsiConsole.MarkupLine(
                        $"  [grey]{Markup.Escape(diagnostic.Name.PadRight(20))}[/] " +
                        $"frames={diagnostic.FrameCount,4}  " +
                        $"bytesConsumed={diagnostic.BytesConsumed,5}");
                }

                continue;
            }

            AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                "CLI.Console.PsxAnimExportRunner.DecodeFailed",
                Markup.Escape(diagnostic.Name),
                Markup.Escape(diagnostic.Error ?? CliHelp.Format(CliHelp.Catalog, "CLI.Console.PsxAnimExportRunner.UnknownError"))));
        }
    }

    private static string DeriveOutputPath(string inputPath)
    {
        var dir = Path.GetDirectoryName(inputPath) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(inputPath);
        return Path.Combine(dir, stem + "_animated.glb");
    }
}
