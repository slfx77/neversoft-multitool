// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

/// <summary>Handles named Downhill Jam J2ME models from their original handset sources.</summary>
internal static class DhjHandsetSkaterExportCommand
{
    internal static bool TryRun(string input, string? id, TextWriter output, MeshExportRequest request,
        Action<MeshExportResult> onPublished)
    {
        var token = request.CancellationToken;
        using var catalog = DhjLevelCatalog.TryOpen(input, token);
        if (catalog is null)
        {
            return false;
        }

        var riders = catalog.Riders;
        if (riders.Count == 0)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingRoster"));
        }

        if (id is null)
        {
            foreach (var rider in riders)
            {
                token.ThrowIfCancellationRequested();
                output.WriteLine($"{rider.Id}\t{rider.Name}");
            }
        }
        else
        {
            var rider = riders.SingleOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            MeshExportCliOptions.ExecuteWithInputRetirement(() =>
                DhjHandsetRiderExport.Write(catalog, rider, request, onPublished));
        }
        return true;
    }
}
