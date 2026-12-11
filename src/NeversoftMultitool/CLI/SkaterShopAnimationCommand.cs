// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.CLI;

/// <summary>Lists or exports source-owned shop and selector actions for named skaters.</summary>
internal static class SkaterShopAnimationCommand
{
    internal static void Run(string input, string? id, string? actionName, bool conflictingOptions, string destination,
        MeshOutputFormat format, TextWriter output, Action<MeshImportRequest, IReadOnlyList<string?>> write,
        CancellationToken token)
    {
        if (id is null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.ShopAnimationRequiresId"));
        }
        if (conflictingOptions)
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.ShopAnimationSelectionConflict"));
        }
        if (!TryRunProject8Psp(input, id, actionName, output, write, token))
        {
            Thps4PcShopAnimationCommand.Run(input, id, actionName, destination, format, output, write, token);
        }
    }

    private static bool TryRunProject8Psp(string input, string id, string? actionName, TextWriter output,
        Action<MeshImportRequest, IReadOnlyList<string?>> write, CancellationToken token)
    {
        var roster = PspProject8SkaterPortraits.ReadInstall(input, token, includePosedPortrait: true);
        if (roster.Count == 0)
        {
            return false;
        }
        var actor = SkaterMeshCommand.SelectPspSkater(roster, id);
        if (actionName is null)
        {
            foreach (var action in PspProject8SkaterPortraitModel.ListActions(actor, token))
            {
                output.WriteLine(action.Name);
            }
            return true;
        }
        var actionId = PspProject8SkaterMotion.FindSelectorAction(actionName)
            ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.UnknownShopAnimation", actionName, actor.Name));
        write(new MeshImportRequest
        {
            Source = actor.Artwork,
            FileName = actor.Artwork.EntryName,
            SourceKind = ModelSourceKind.XbxScene,
            OutputStem = $"{actor.Id}__{actionId}",
            PspRemixSkater = actor,
            PspProject8SelectorAction = actionId,
            CancellationToken = token
        }, PspProject8SkaterPortraitModel.ProtectedInputs(actor));
        return true;
    }
}
