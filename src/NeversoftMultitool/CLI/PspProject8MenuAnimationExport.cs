// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Spectre.Console;

namespace NeversoftMultitool.CLI;

/// <summary>Supplies the original rig for the SKA command when the input is a Project 8 PSP menu archive.</summary>
internal static class PspProject8MenuAnimationExport
{
    internal static int? TryExport(string input, string output, MeshOutputFormat format, string? blenderHelperPath,
        bool verbose, CancellationToken token)
    {
        var library = PspProject8MenuAnimationCatalog.ReadInput(input, token);
        if (library is null)
        {
            return null;
        }
        const string stem = "project8-psp-menu-actions";
        var sourceClips = library.Clips.Select(clip => (clip.Registration.Name, clip.Animation)).ToArray();
        var document = SkaModelDocumentBuilder.BuildSkeletonOnly(library.Rig, sourceClips, stem);
        if (document.Animations.Count != sourceClips.Length || document.Animations.Any(action => action.Channels.Count == 0))
        {
            throw new InvalidDataException("A registered Project 8 PSP menu action has no bound joint channels.");
        }
        for (var index = 0; index < sourceClips.Length; index++)
        {
            RetainEndHold(document.Animations[index], sourceClips[index].Animation.Duration);
        }
        if (verbose)
        {
            foreach (var clip in library.Clips)
            {
                token.ThrowIfCancellationRequested();
                AnsiConsole.WriteLine(clip.Registration.Name);
            }
        }
        AnsiConsole.MarkupLine(CliHelp.Markup(CliHelp.Catalog, "CLI.Console.Ska.FoundSKAFiles", sourceClips.Length));
        var result = SkaCommand.ExportDocument(document, output, stem, format, blenderHelperPath, token);
        return result.OutputPaths.Count > 0 ? 0 : 1;
    }

    private static void RetainEndHold(ModelAnimation action, float duration)
    {
        // The source holds the last pose to the clip boundary. One endpoint keeps that interval
        // in export formats that derive action duration from their last key.
        var last = action.Channels.MaxBy(static channel => channel.Times[^1])!;
        if (last.Times[^1] >= duration)
        {
            return;
        }
        var final = last.Values.AsSpan(last.Values.Length - last.ValueStride);
        action.Channels[action.Channels.IndexOf(last)] = new ModelAnimationChannel
        {
            SkeletonIndex = last.SkeletonIndex,
            BoneIndex = last.BoneIndex,
            Property = last.Property,
            Interpolation = last.Interpolation,
            Times = [.. last.Times, duration],
            Values = [.. last.Values, .. final]
        };
    }
}
