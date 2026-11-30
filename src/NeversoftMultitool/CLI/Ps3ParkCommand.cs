// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.CLI;

internal static class Ps3ParkCommand
{
    private sealed record Region(string Package, LevelMeshCommand.Park Row);

    internal static bool TryExport(string path, string? name, LevelMeshCommand.ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        var regions = FindRegions(path);
        if (regions.Length != 0)
        {
            var rows = regions.Select(region => region.Row).ToArray();
            if (name is null && !path.EndsWith(".scn.ps3", StringComparison.OrdinalIgnoreCase))
            {
                LevelMeshCommand.RunNamed(rows, ModelSourceKind.XbxScene, null, options, invocation, token);
                return true;
            }
            var region = SelectRegion(regions, name);
            var park = OpenRegion(path, region, token);
            Export(park, new(park.Name, park.Zone, park.Main), name, options, invocation, token);
            return true;
        }

        var project8 = P8Ps3ParkSource.TryOpen(path, token);
        if (project8 is null) return false;
        Export(project8, new(P8Ps3ParkSource.Name, "z_cretepark", project8.Main), name, options, invocation, token);
        return true;
    }

    private static void Export(IDisposable owner, LevelMeshCommand.Park row, string? name,
        LevelMeshCommand.ExportOptions options, InvocationConfiguration invocation, CancellationToken token)
    {
        IDisposable? retained = owner;
        try
        {
            LevelMeshCommand.RunNamed([row], ModelSourceKind.XbxScene, name, options, invocation, token);
        }
        catch (Exception failure) when (MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, owner);
            retained = null;
            throw;
        }
        finally
        {
            retained?.Dispose();
        }
    }

    internal static (AssetSource Scene, MeshRenderArchiveInput? Archive, MediaInputOwner Inputs, PspRemixParkCatalog.Park? Psp)?
        TryOpenRender(string path, string? name, CancellationToken token)
    {
        var regions = FindRegions(path);
        if (regions.Length > 0)
        {
            var park = OpenRegion(path, SelectRegion(regions, name), token);
            return Adopt(park.Main, park, token);
        }

        var project8 = P8Ps3ParkSource.TryOpen(path, token);
        if (project8 is null) return null;
        try
        {
            if (name is not null)
                LevelMeshCommand.SelectPark([new LevelMeshCommand.Park(P8Ps3ParkSource.Name, "z_cretepark", project8.Main)], name);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [new ExploreArchiveOwner(project8)], nameof(Ps3ParkCommand));
            throw;
        }
        return Adopt(project8.Main, project8, token);
    }

    private static Region[] FindRegions(string path) =>
        ProvingGroundPs3ParkSource.FindPackages(path).Select(package =>
        {
            if (!ProvingGroundPs3ParkSource.TryGetRegion(Path.GetFileName(package), out var name, out var zone))
                throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.SceneRequiresMain"));
            return new Region(package, new(name, zone, Path.GetFileName(package), false));
        }).ToArray();

    private static Region SelectRegion(Region[] regions, string? name)
    {
        if (name is null)
            return regions.Length == 1 ? regions[0] : throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.SelectPark"));
        var row = LevelMeshCommand.SelectPark(regions.Select(region => region.Row).ToArray(), name);
        return regions.First(region => ReferenceEquals(region.Row, row));
    }

    private static ProvingGroundPs3ParkSource OpenRegion(string input, Region region, CancellationToken token)
    {
        // An explicit expanded scene keeps its identity so a prop cannot be substituted for the main.
        var path = Directory.Exists(input) ? region.Package : input;
        return ProvingGroundPs3ParkSource.TryOpen(path, token)
            ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", region.Row.FileName));
    }

    private static (AssetSource Scene, MeshRenderArchiveInput? Archive, MediaInputOwner Inputs, PspRemixParkCatalog.Park? Psp)
        Adopt(AssetSource scene, IDisposable owner, CancellationToken token)
    {
        if (scene is ArchiveAssetSource member)
        {
            var archive = MeshRenderArchiveInput.Adopt(member, owner, token);
            return (member, archive, new MediaInputOwner(archive), null);
        }
        return (scene, null, new MediaInputOwner(new ExploreArchiveOwner(owner)), null);
    }
}
