// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Opens a GBA skater as the Models gallery's original cartridge row.</summary>
internal static class GbaSkaterRenderInput
{
    internal static (MeshFileEntry Row, MediaInputOwner Inputs) Open(string path, string id, CancellationToken token)
    {
        return NdsCartridgeInputs.Run(inputs =>
        {
            var roster = GbaSkaterRoster.Open(path, inputs, token)
                ?? throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingGbaRoster"));
            var skater = roster.Select(id);
            var source = skater.Source;
            var row = GbaMeshRows.TryCreate(source, MeshFileKind.GbaModel, source.DisplayName, source.Entry.FullName)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.MissingModel", id));
            row.SourceLifetime = roster.Owner;
            token.ThrowIfCancellationRequested();
            var retained = new MediaInputOwner(inputs.AsEnumerable().Reverse().ToArray());
            inputs.Clear();
            return (row, retained);
        });
    }
}
