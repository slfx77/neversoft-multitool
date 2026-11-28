// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.CLI;

internal static class P8Ps3ParkCommand
{
    // levels.qb names Z_Cretepark "Skate Park".
    private static LevelMeshCommand.Park Row(P8Ps3ParkSource park) =>
        new(P8Ps3ParkSource.Name, "z_cretepark", park.Main);

    internal static bool TryExport(string path, string? name, LevelMeshCommand.ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        P8Ps3ParkSource? park = null;
        try
        {
            park = P8Ps3ParkSource.TryOpen(path, token);
            if (park is null)
            {
                return false;
            }
            LevelMeshCommand.RunNamed([Row(park)], ModelSourceKind.XbxScene, name, options, invocation, token);
            return true;
        }
        catch (Exception failure) when (park is not null && MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, park);
            park = null;
            throw;
        }
        finally
        {
            park?.Dispose();
        }
    }

    internal static (AssetSource Scene, MeshRenderArchiveInput? Archive, MediaInputOwner Inputs, PspRemixParkCatalog.Park? Psp)
        OpenRender(P8Ps3ParkSource park, string? name, CancellationToken token)
    {
        try
        {
            if (name is not null)
            {
                LevelMeshCommand.Park[] rows = [Row(park)];
                LevelMeshCommand.SelectPark(rows, name);
            }
            token.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [new ExploreArchiveOwner(park)], nameof(P8Ps3ParkCommand));
            throw;
        }
        if (park.Main is ArchiveAssetSource member)
        {
            var archive = MeshRenderArchiveInput.Adopt(member, park, token);
            return (member, archive, new MediaInputOwner(archive), null);
        }
        return (park.Main, null, new MediaInputOwner(new ExploreArchiveOwner(park)), null);
    }
}
