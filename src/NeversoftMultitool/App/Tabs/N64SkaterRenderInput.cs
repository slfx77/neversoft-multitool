// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Prepares the selected retail outfit from the cartridge that owns its shell and render bank.</summary>
internal static class N64SkaterRenderInput
{
    internal static (MeshFileEntry Row, MediaInputOwner Inputs, string Id) Open(string cartridge, string id,
        CancellationToken token)
    {
        return NdsCartridgeInputs.Run(inputs =>
        {
            token.ThrowIfCancellationRequested();
            var archive = ArchiveAssetBackend.TryOpen(cartridge)
                          ?? throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingN64Roster"));
            inputs.Add(new ExploreArchiveOwner(archive.FileSystem));
            var actor = N64SkaterExportCommand.Select(archive, id, token);
            var shell = actor.Source;
            var row = MeshConverterTabFileScanner.ScanN64ModelFile(shell, shell.DisplayName, rootDir: "")
                      ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.MissingModel", actor.Id));
            // Adopt owns the cartridge on success, cancellation and rejected occurrence.
            inputs.Clear();
            var retained = MeshRenderArchiveInput.Adopt(shell, archive.FileSystem, token);
            row.NativeArchiveInput = retained;
            return (row, new MediaInputOwner(retained), actor.Id);
        });
    }
}
