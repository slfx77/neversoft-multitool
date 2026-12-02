// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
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
        var regions = MeshExportCliOptions.ExecuteWithInputRetirement(() => FindRegions(path, token));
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
            LevelMeshCommand.RunOwnedNamed(park, new(park.Name, park.Zone, park.Main), name, options, invocation, token);
            return true;
        }

        var project8 = FindProject8Parks(path);
        if (project8.Length == 0)
        {
            return false;
        }
        if (name is null)
        {
            var rows = new List<LevelMeshCommand.Park>(project8.Length);
            ExceptionDispatchInfo? firstInvalidPackage = null;
            foreach (var region in project8)
            {
                try
                {
                    using var park = P8Ps3ParkSource.TryOpen(SelectedPath(path, region), token);
                    if (park is not null)
                    {
                        rows.Add(new(park.ParkName, park.Zone, park.Main.EntryName, false));
                    }
                }
                catch (Exception failure) when (project8.Length > 1 &&
                    failure is InvalidDataException or IOException && ArchiveFileSystem.IsUnmarkedInputFailure(failure))
                {
                    token.ThrowIfCancellationRequested();
                    firstInvalidPackage ??= ExceptionDispatchInfo.Capture(failure);
                }
            }
            if (rows.Count == 0)
            {
                firstInvalidPackage?.Throw();
                return false;
            }
            LevelMeshCommand.RunNamed(rows.ToArray(), ModelSourceKind.XbxScene, null, options, invocation, token);
            return true;
        }

        var selected = OpenProject8Park(path, SelectRegion(project8, name), token);
        LevelMeshCommand.RunOwnedNamed(selected, new(selected.ParkName, selected.Zone, selected.Main), name, options, invocation, token);
        return true;
    }

    internal static (AssetSource Scene, MeshRenderArchiveInput? Archive, MediaInputOwner Inputs, PspRemixParkCatalog.Park? Psp)?
        TryOpenRender(string path, string? name, CancellationToken token)
    {
        var regions = FindRegions(path, token);
        if (regions.Length > 0)
        {
            var park = OpenRegion(path, SelectRegion(regions, name), token);
            return Adopt(park.Main, park, token);
        }

        var project8 = FindProject8Parks(path);
        if (project8.Length == 0)
        {
            return null;
        }
        var selected = OpenProject8Park(path, SelectRegion(project8, name), token);
        return Adopt(selected.Main, selected, token);
    }

    private static Region[] FindRegions(string path, CancellationToken token) =>
        ProvingGroundPs3ParkSource.FindOwnedPackages(path, token).Select(package =>
        {
            if (!ProvingGroundPs3ParkSource.TryGetRegion(Path.GetFileName(package), out var name, out var zone))
            {
                throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.SceneRequiresMain"));
            }
            return new Region(package, new(name, zone, Path.GetFileName(package), false));
        }).ToArray();

    private static Region[] FindProject8Parks(string path) =>
        P8Ps3ParkSource.FindPackages(path).Select(package =>
        {
            var packageName = Path.GetFileName(package);
            if (!P8Ps3ParkSource.TryGetPark(packageName, out var name, out var zone))
            {
                throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.SceneRequiresMain"));
            }
            return new Region(package, new(name, zone, packageName, false));
        }).ToArray();

    private static Region SelectRegion(Region[] regions, string? name)
    {
        if (name is null)
        {
            return regions.Length == 1 ? regions[0] : throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.SelectPark"));
        }
        var row = LevelMeshCommand.SelectPark(regions.Select(region => region.Row).ToArray(), name);
        return regions.First(region => ReferenceEquals(region.Row, row));
    }

    private static ProvingGroundPs3ParkSource OpenRegion(string input, Region region, CancellationToken token)
    {
        // An explicit expanded scene keeps its identity so a prop cannot be substituted for the main.
        return ProvingGroundPs3ParkSource.TryOpen(SelectedPath(input, region), token)
            ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", region.Row.FileName));
    }

    private static P8Ps3ParkSource OpenProject8Park(string input, Region region, CancellationToken token) =>
        P8Ps3ParkSource.TryOpen(SelectedPath(input, region), token)
        ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", region.Row.FileName));

    private static string SelectedPath(string input, Region region) => Directory.Exists(input) ? region.Package : input;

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
