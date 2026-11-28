// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

internal static class P8Ps3ParkRows
{
    // WinUI's picker can filter on the final .ps3 extension only.
    internal static bool IsOtherPs3File(string path) =>
        path.EndsWith(".ps3", StringComparison.OrdinalIgnoreCase) &&
        !Path.GetFileName(path).Equals(P8Ps3ParkSource.PrimaryName, StringComparison.OrdinalIgnoreCase);

    internal static void AddFolder(List<MeshFileEntry> rows, List<string> packages, string folder,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        if (packages.Count == 0)
        {
            return;
        }
        // An expanded original main already has its normal Models/Levels row. Other SCNs
        // (including nearby level props) cannot stand in for the main of this installation.
        var expanded = rows.Where(static row => row.IsP8Ps3Park)
            .Select(static row => row.Source.FileSystemPath is { } path ? P8Ps3ParkSource.FindPrimaryPackage(path) : null)
            .Where(static path => path is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            token.ThrowIfCancellationRequested();
            if (expanded.Contains(Path.GetFullPath(package)))
            {
                continue;
            }
            try
            {
                using var park = P8Ps3ParkSource.ReadFolderPackage(package, owner, token);
                if (park?.Main is not ArchiveAssetSource source)
                {
                    continue;
                }
                var scene = Project8Ps3ParkSceneFile.Parse(source.ReadBytes(), park.GeometryVram.ReadBytes(), token);
                rows.Add(new MeshFileEntry
                {
                    Source = source,
                    FileName = source.EntryName,
                    FilePath = source.DisplayName,
                    RelativePath = $"{Path.GetRelativePath(folder, package)}::{source.Entry.FullName}",
                    BrowserName = P8Ps3ParkSource.Name,
                    Format = "PS3 (Project 8 park)",
                    IsP8Ps3Park = true,
                    ObjectCount = scene.Sectors.Length,
                    MeshCount = scene.Sectors.Sum(static sector => sector.Meshes.Length)
                });
            }
            catch (Exception failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure) &&
                                            failure is InvalidDataException or IOException)
            {
                token.ThrowIfCancellationRequested();
            }
            catch (Exception failure)
            {
                if (DdxCompanionTextureCache.GetRetirement(failure) is { } pending)
                {
                    owner.RetainFailedInput(pending);
                }
                throw;
            }
        }
    }
}
