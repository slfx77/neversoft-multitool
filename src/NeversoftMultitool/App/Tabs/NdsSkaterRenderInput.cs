// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Retains a DS skater's original cartridge and prepares its selected action for native capture.</summary>
internal static class NdsSkaterRenderInput
{
    internal static (MeshFileEntry Row, MediaInputOwner Inputs)? TryOpen(string path, string id, CancellationToken token)
    {
        return NdsCartridgeInputs.Run<(MeshFileEntry, MediaInputOwner)?>(inputs =>
        {
            if (NdsSkaterRoster.Open(path, inputs, token) is not { } roster)
            {
                return null;
            }
            var actor = roster.Select(id);
            var row = NdsSkaterRows.Create(actor, Directory.Exists(path) ? path : null)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.NdsMissingSelectionPose", actor.Id));
            row.SourceLifetime = roster.Owner;
            var retained = new MediaInputOwner(inputs.AsEnumerable().Reverse().ToArray());
            inputs.Clear(); // The native capture owner now holds the cartridge and folder.
            return (row, retained);
        });
    }

    internal static MeshPreviewResult PrepareAction(MeshFileEntry entry, int clipIndex, CancellationToken token)
    {
        if (entry.NdsSkater is not { } actor)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.NdsActionNeedsSkater"));
        }
        var document = NdsSkaterModel.BuildActionPreview(actor, clipIndex, token);
        return MeshNativePreviewPreparation.Prepare(entry, document, [], false, null, out var reason, token)
            ?? throw new NotSupportedException(reason ?? CliHelp.Get("CLI.Console.MeshRender.NdsActionUnavailable"));
    }
}
