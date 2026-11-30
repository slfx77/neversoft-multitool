// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool;

internal static class P8XenParkRows
{
    internal static void AddFolder(List<MeshFileEntry> rows, IEnumerable<string> packages, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        foreach (var package in packages)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var backend = owner.OpenFolderArchive(package, token, ".xen", ArchiveAssetType.Pak);
                if (backend is not null && P8XenParkSource.FindMain(backend, token) is { } main &&
                    MeshConverterTabFileScanner.ScanFile(main, token) is { IsP8XenPark: true } row)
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
