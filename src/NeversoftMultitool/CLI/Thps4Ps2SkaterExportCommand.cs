// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.CLI;

/// <summary>Lists or exports outfits from the original THPS4 PlayStation 2 shop.</summary>
internal static class Thps4Ps2SkaterExportCommand
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "The finally block disposes the catalog unless a pending writer has taken ownership.")]
    internal static bool TryRun(string input, string? id, TextWriter output,
        Action<MeshImportRequest> write, CancellationToken token)
    {
        var shop = MeshExportCliOptions.ExecuteWithInputRetirement(() => Thps4Ps2ShopCatalog.TryOpen(input, token));
        if (shop is null)
        {
            return false;
        }
        try
        {
            if (shop.Entries.Count == 0)
            {
                throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingPs2Outfits"));
            }
            if (id is null)
            {
                foreach (var entry in shop.Entries)
                {
                    output.WriteLine($"{entry.Id}\t{entry.DisplayName}");
                }
                return true;
            }
            var selected = shop.Find(id)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            write(new MeshImportRequest
            {
                Source = shop.ProfileSource,
                FileName = shop.ProfileSource.EntryName,
                OutputStem = selected.Id,
                SourceKind = ModelSourceKind.Ps2Scene,
                Thps4Ps2Skater = new(shop, selected),
                CancellationToken = token
            });
            return true;
        }
        catch (Exception failure) when (MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, shop);
            shop = null;
            throw;
        }
        finally
        {
            shop?.Dispose();
        }
    }
}
