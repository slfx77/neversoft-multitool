using System.CommandLine;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Single-file CLI: parse a PSX character, decode its embedded animations,
///     and emit an animated <c>.glb</c> through the unified
///     <see cref="ModelExportService" /> pipeline.
/// </summary>
public static class PsxAnimExportCommand
{
    public static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var inputArgument = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.inputArgument.Help")
        };
        var outputOption = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.outputOption.Help")
        };
        var animOption = new Option<int>("--anim")
        {
            Description = CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.animOption.Help"),
            DefaultValueFactory = _ => -1
        };
        var animSourceOption = new Option<string?>("--anim-source")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.animSourceOption.Help")
        };
        var fpsOption = new Option<float>("--fps")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.fpsOption.Help"),
            DefaultValueFactory = _ => new PsxAnimationOptions().Fps
        };
        var nameOption = new Option<string?>("--name")
        {
            Description = CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.nameOption.Help")
        };
        var noRotOption = new Option<bool>("--no-rot")
        {
            Description = CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.noRotOption.Help")
        };
        var noTransOption = new Option<bool>("--no-trans")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.noTransOption.Help")
        };
        var oneShotOption = new Option<bool>("--one-shot")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.oneShotOption.Help")
        };
        var transBonesOption = new Option<string?>("--trans-bones")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.transBonesOption.Help")
        };
        var transDivisorScaleOption = new Option<float>("--trans-divisor-scale")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.transDivisorScaleOption.Help"),
            DefaultValueFactory = _ => new PsxAnimationOptions().TranslationDivisorScale
        };
        var transAbsoluteOption = new Option<bool>("--trans-absolute")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.transAbsoluteOption.Help"),
            DefaultValueFactory = _ => new PsxAnimationOptions().AbsoluteTranslation
        };
        var transEngineWorldOption = new Option<bool>("--trans-engine-world")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.transEngineWorldOption.Help")
        };
        var rotComposeOption = new Option<string>("--rot-compose")
        {
            Description = CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.rotComposeOption.Help"),
            DefaultValueFactory = _ => "yxz"
        };
        var rotScaleOption = new Option<float>("--rot-scale")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.rotScaleOption.Help"),
            DefaultValueFactory = _ => 1f
        };
        var legacyChainOption = new Option<bool>("--legacy-rot-chain")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.legacyChainOption.Help")
        };
        var flatSkeletonOption = new Option<bool>("--psx-flat-skeleton")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.flatSkeletonOption.Help")
        };
        var flatBonesOption = new Option<string?>("--psx-flat-bones")
        {
            Description =
                CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.flatBonesOption.Help")
        };
        var verboseOption = new Option<bool>("-v", "--verbose")
        {
            Description = CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.verboseOption.Help")
        };
        var formatOption = MeshExportCliOptions.CreateFormatOption();
        var blenderHelperOption = MeshExportCliOptions.CreateBlenderHelperOption();

        var command = new Command("psx-anim-export",
            CliHelp.Get("CLI.Help.PsxAnimExportCommand.Create.command.Help"));
        command.Arguments.Add(inputArgument);
        command.Options.Add(outputOption);
        command.Options.Add(animOption);
        command.Options.Add(animSourceOption);
        command.Options.Add(fpsOption);
        command.Options.Add(nameOption);
        command.Options.Add(noRotOption);
        command.Options.Add(noTransOption);
        command.Options.Add(oneShotOption);
        command.Options.Add(transBonesOption);
        command.Options.Add(transDivisorScaleOption);
        command.Options.Add(transAbsoluteOption);
        command.Options.Add(transEngineWorldOption);
        command.Options.Add(rotComposeOption);
        command.Options.Add(rotScaleOption);
        command.Options.Add(legacyChainOption);
        command.Options.Add(flatSkeletonOption);
        command.Options.Add(flatBonesOption);
        command.Options.Add(formatOption);
        command.Options.Add(blenderHelperOption);
        command.Options.Add(verboseOption);

        command.SetAction((parseResult, cancellationToken) =>
        {
            using var localization = CliHelp.Use(catalog);
            cancellationToken.ThrowIfCancellationRequested();
            var input = parseResult.GetValue(inputArgument)!;
            var output = parseResult.GetValue(outputOption);
            var anim = parseResult.GetValue(animOption);
            var animSource = parseResult.GetValue(animSourceOption);
            var fps = parseResult.GetValue(fpsOption);
            var name = parseResult.GetValue(nameOption);
            var noRot = parseResult.GetValue(noRotOption);
            var noTrans = parseResult.GetValue(noTransOption);
            var oneShot = parseResult.GetValue(oneShotOption);
            var transBones = parseResult.GetValue(transBonesOption);
            var transDivisorScale = parseResult.GetValue(transDivisorScaleOption);
            var transAbsolute = parseResult.GetValue(transAbsoluteOption);
            var transEngineWorld = parseResult.GetValue(transEngineWorldOption);
            var rotCompose = parseResult.GetValue(rotComposeOption);
            var rotScale = parseResult.GetValue(rotScaleOption);
            var legacyChain = parseResult.GetValue(legacyChainOption);
            var flatSkeleton = parseResult.GetValue(flatSkeletonOption);
            var flatBones = parseResult.GetValue(flatBonesOption);
            var formatValue = parseResult.GetValue(formatOption);
            var blenderHelper = parseResult.GetValue(blenderHelperOption);
            var verbose = parseResult.GetValue(verboseOption);
            if (!MeshExportCliOptions.ValidateFormat(formatValue, out var format))
            {
                return Task.FromResult(1);
            }

            if (!TryParseBoneList(transBones, "--trans-bones", out var translationBoneFilter))
            {
                return Task.FromResult(1);
            }

            if (!TryParseBoneList(flatBones, "--psx-flat-bones", out var flatBoneFilter))
            {
                return Task.FromResult(1);
            }

            var opts = new PsxAnimationOptions(
                noRot,
                noTrans,
                ParseRotCompose(rotCompose ?? "yxz"),
                fps,
                legacyChain,
                SanitizeRotationScale(rotScale),
                translationBoneFilter,
                SanitizePositiveScale(transDivisorScale, "--trans-divisor-scale"),
                transAbsolute,
                transEngineWorld,
                oneShot);
            return Task.FromResult(PsxAnimExportRunner.Run(
                input, output, animSource, anim, name, opts, format, blenderHelper,
                flatSkeleton, flatBoneFilter, verbose, cancellationToken));
        });

        return command;
    }

    private static PsxRotationCompose ParseRotCompose(string s)
    {
        if (Enum.TryParse<PsxRotationCompose>(s, true, out var compose))
        {
            return compose;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
            "CLI.Console.PsxAnimExport.WarningUnknownRotComposeValueUsing",
            Markup.Escape(s)));
        return PsxRotationCompose.YXZ;
    }

    private static float SanitizeRotationScale(float value)
    {
        if (float.IsFinite(value) && value >= 0f)
        {
            return value;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExport.WarningInvalidRotScaleValueUsing", value));
        return 1f;
    }

    private static float SanitizePositiveScale(float value, string optionName)
    {
        if (float.IsFinite(value) && value > 0f)
        {
            return value;
        }

        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.PsxAnimExport.WarningInvalidValueUsing10", optionName, value));
        return 1f;
    }

    private static bool TryParseBoneList(
        string? value,
        string optionName,
        out IReadOnlySet<int>? boneFilter)
    {
        boneFilter = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        var parsed = new HashSet<int>();
        foreach (var rawPart in value.Split(',',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dash = rawPart.IndexOf('-', StringComparison.Ordinal);
            if (dash > 0)
            {
                if (!int.TryParse(rawPart[..dash], out var start)
                    || !int.TryParse(rawPart[(dash + 1)..], out var end)
                    || start < 0
                    || end < start)
                {
                    AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                        "CLI.Console.PsxAnimExport.ErrorInvalidRange",
                        optionName,
                        Markup.Escape(rawPart)));
                    return false;
                }

                for (var bone = start; bone <= end; bone++)
                {
                    parsed.Add(bone);
                }

                continue;
            }

            if (!int.TryParse(rawPart, out var index) || index < 0)
            {
                AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog,
                    "CLI.Console.PsxAnimExport.ErrorInvalidIndex",
                    optionName,
                    Markup.Escape(rawPart)));
                return false;
            }

            parsed.Add(index);
        }

        if (parsed.Count == 0)
        {
            return true;
        }

        boneFilter = parsed;
        return true;
    }
}
