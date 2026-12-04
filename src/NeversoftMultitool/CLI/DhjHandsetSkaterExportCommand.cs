// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

/// <summary>Handles named Downhill Jam J2ME models from their original handset sources.</summary>
internal static class DhjHandsetSkaterExportCommand
{
    internal static Option<string?> CreateAnimationLoopOption()
    {
        var option = new Option<string?>("--dhj-animation-loop")
        {
            Description = CliHelp.Get("CLI.MeshSkater.DhjAnimationLoop"),
            HelpName = "tutorial|race"
        };
        option.AcceptOnlyFromAmong("tutorial", "race");
        return option;
    }

    internal static void RunAnimation(string input, string? id, string loop, bool otherAnimation, TextWriter output,
        MeshExportRequest request, Action<MeshExportResult> onPublished)
    {
        if (id is null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.DhjAnimationRequiresId"));
        }
        if (otherAnimation)
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.ShopAnimationSelectionConflict"));
        }
        if (request.Format != MeshOutputFormat.Glb)
        {
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.DhjAnimationFormat"));
        }
        if (!TryRun(input, id, output, request, onPublished, loop))
        {
            throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.DhjAnimationRequiresHandset"));
        }
    }

    internal static bool TryRun(string input, string? id, TextWriter output, MeshExportRequest request,
        Action<MeshExportResult> onPublished, string? animationLoop = null)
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
            MeshExportCliOptions.ExecuteWithInputRetirement(() => animationLoop is null
                ? DhjHandsetRiderExport.Write(catalog, rider, request, onPublished)
                : DhjHandsetRiderExport.WriteAnimation(catalog, rider, animationLoop, request, onPublished));
        }
        return true;
    }
}
