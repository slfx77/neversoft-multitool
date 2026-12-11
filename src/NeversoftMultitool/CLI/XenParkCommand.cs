// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.CLI;

/// <summary>Uses the same owned Xbox 360 park occurrence for export and still-image capture.</summary>
internal static class XenParkCommand
{
    internal static bool TryExport(string path, string? name, LevelMeshCommand.ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        var catalog = FindCatalog(path, token);
        if (catalog.Count == 0)
        {
            return false;
        }

        var rows = CreateRows(catalog);
        if (name is null)
        {
            LevelMeshCommand.RunNamed(rows, ModelSourceKind.XbxScene, null, options, invocation, token);
        }
        else
        {
            var selected = Select(catalog, rows, name);
            if (P8XenParkSource.FindExpandedPackage(path) is not null)
            {
                var loose = new FileSystemAssetSource(path);
                LevelMeshCommand.RunOwnedNamed(loose.OpenRead(token), new(selected.Name, selected.Zone, loose),
                    name, options, invocation, token);
                return true;
            }
            var source = Open(selected, token);
            LevelMeshCommand.RunOwnedNamed(source.Backend.FileSystem, new(selected.Name, selected.Zone, source),
                name, options, invocation, token);
        }
        return true;
    }

    internal static FileSystemAssetSource? TrySelectExpanded(string path, string? name, CancellationToken token)
    {
        if (P8XenParkSource.FindExpandedPackage(path) is null || P8XenParkSource.FindCatalog(path, token) is not [var park])
        {
            return null;
        }
        if (name is not null)
        {
            _ = LevelMeshCommand.SelectPark(CreateRows([park]), name);
        }
        return new FileSystemAssetSource(path);
    }

    internal static ArchiveAssetSource? TryOpenRender(string path, string? name, CancellationToken token)
    {
        var catalog = FindCatalog(path, token);
        if (catalog.Count == 0)
        {
            return null;
        }
        if (name is null && catalog.Count != 1)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.SelectPark"));
        }
        var park = name is null ? catalog[0] : Select(catalog, CreateRows(catalog), name);
        return Open(park, token);
    }

    private static IReadOnlyList<XenParkListing> FindCatalog(string path, CancellationToken token) =>
        P8XenParkSource.FindCatalog(path, token) is { Count: > 0 } project8
            ? project8
            : ProvingGroundXenParkSource.FindCatalog(path, token);

    private static LevelMeshCommand.Park[] CreateRows(IReadOnlyList<XenParkListing> parks) =>
        parks.Select(park => new LevelMeshCommand.Park(park.Name, park.Zone, park.MemberName, false)).ToArray();

    private static XenParkListing Select(IReadOnlyList<XenParkListing> catalog,
        LevelMeshCommand.Park[] rows, string selector)
    {
        var row = LevelMeshCommand.SelectPark(rows, selector);
        return catalog[Array.IndexOf(rows, row)];
    }

    private static ArchiveAssetSource Open(XenParkListing park, CancellationToken token) =>
        P8XenParkSource.TryOpen(park.Package, token) ??
            ProvingGroundXenParkSource.TryOpen(park.Package, token) ??
            throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", park.MemberName));
}
