// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool;

internal static class Xbox360ParkRows
{
    internal static bool IsOtherXenFile(string path) =>
        path.EndsWith(".xen", StringComparison.OrdinalIgnoreCase) &&
        !path.EndsWith(".pak.xen", StringComparison.OrdinalIgnoreCase) && P8XenParkSource.FindExpandedPackage(path) is null;

    internal static void AddFolder(List<MeshFileEntry> rows, IEnumerable<string> packages, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        var represented = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.IsP8XenPark && row.Source.FileSystemPath is { } file &&
                P8XenParkSource.FindExpandedPackage(file) is { } package)
            {
                represented.Add(package);
            }
        }

        foreach (var package in packages)
        {
            token.ThrowIfCancellationRequested();
            if (represented.Contains(Path.GetFullPath(package)))
            {
                continue;
            }
            try
            {
                var backend = owner.OpenFolderArchive(package, token, ".xen", ArchiveAssetType.Pak);
                var main = backend is null ? null : P8XenParkSource.FindMain(backend, token) ??
                    ProvingGroundXenParkSource.FindMain(backend, token);
                if (main is not null && MeshConverterTabFileScanner.ScanFile(main, token) is { } row &&
                    (row.IsP8XenPark || row.IsProvingGroundXenPark))
                {
                    rows.Add(row);
                }
            }
            catch (Exception failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure) &&
                                            failure is InvalidDataException or IOException)
            {
                token.ThrowIfCancellationRequested();
            }
        }
    }
}
