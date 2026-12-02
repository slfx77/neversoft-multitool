// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

internal static class Ps3ParkRows
{
    internal static bool IsPrimary(string name) =>
        P8Ps3ParkSource.TryGetPark(Path.GetFileName(name), out _, out _) ||
        ProvingGroundPs3ParkSource.TryGetRegion(Path.GetFileName(name), out _, out _) ||
        ProvingGroundPs3PropSource.IsPackage(name);

    // The Windows file picker can filter only the final extension.
    internal static bool IsOtherPs3File(string path) =>
        path.EndsWith(".ps3", StringComparison.OrdinalIgnoreCase) && !IsPrimary(path);

    internal static void AddFolder(List<MeshFileEntry> rows, List<string> packages, string folder,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        if (packages.Count == 0)
        {
            return;
        }
        // An expanded original main already has its normal Models/Levels row. Other SCNs
        // (including nearby level props) cannot stand in for the main of this installation.
        var represented = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expandedRegions = new Dictionary<string, MeshFileEntry>(StringComparer.OrdinalIgnoreCase);
        var redundant = new HashSet<MeshFileEntry>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Source.FileSystemPath is not { } path) continue;
            if (row.IsP8Ps3Park && P8Ps3ParkSource.FindPrimaryPackage(path) is { } primary)
                represented.Add(primary);
            else if (row.IsProvingGroundPs3Park)
            {
                foreach (var package in ProvingGroundPs3ParkSource.FindPackages(path))
                {
                    var identity = PackageIdentity(package);
                    if (expandedRegions.TryGetValue(identity, out var previous))
                    {
                        var raw = StringComparer.OrdinalIgnoreCase.Equals(package, identity);
                        redundant.Add(raw ? previous : row);
                        if (!raw) continue;
                    }
                    expandedRegions[identity] = row;
                    represented.Add(identity);
                }
            }
        }
        rows.RemoveAll(redundant.Contains);
        var seenPropModels = new Dictionary<string, HashSet<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages.OrderBy(p => !StringComparer.OrdinalIgnoreCase.Equals(p, PackageIdentity(p))))
        {
            token.ThrowIfCancellationRequested();
            var identity = PackageIdentity(package);
            if (represented.Contains(identity))
            {
                continue;
            }
            try
            {
                var expectedProps = ProvingGroundPs3PropSource.ExpectedModelCount(package);
                if (expectedProps > 0)
                {
                    if (!seenPropModels.TryGetValue(identity, out var seen))
                    {
                        seen = [];
                        seenPropModels.Add(identity, seen);
                    }
                    if (seen.Count < expectedProps)
                    {
                        AddProps(rows, package, owner, seen, token);
                    }
                }
                else if (ProvingGroundPs3ParkSource.TryGetRegion(Path.GetFileName(package), out _, out _))
                {
                    using var park = ProvingGroundPs3ParkSource.ReadFolderPackage(package, owner, token);
                    if (park?.Main is ArchiveAssetSource source)
                    {
                        AddRow(source, park.Parse(source.ReadBytes(), token), park.Name, true);
                        represented.Add(identity);
                    }
                }
                else
                {
                    using var park = P8Ps3ParkSource.ReadFolderPackage(package, owner, token);
                    if (park?.Main is ArchiveAssetSource source)
                    {
                        AddRow(source, Project8Ps3ParkSceneFile.Parse(source.ReadBytes(), park.GeometryVram.ReadBytes(), token),
                            park.ParkName, false);
                        represented.Add(identity);
                    }
                }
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

            void AddRow(ArchiveAssetSource source, XbxScene scene, string name, bool provingGround)
            {
                rows.Add(new MeshFileEntry
                {
                    Source = source,
                    FileName = source.EntryName,
                    FilePath = source.DisplayName,
                    RelativePath = $"{Path.GetRelativePath(folder, package)}::{source.Entry.FullName}",
                    BrowserName = name,
                    Format = provingGround ? "PS3 (Proving Ground level)" : "PS3 (Project 8 park)",
                    IsP8Ps3Park = !provingGround,
                    IsProvingGroundPs3Park = provingGround,
                    ObjectCount = scene.Sectors.Length,
                    MeshCount = scene.Sectors.Sum(static sector => sector.Meshes.Length)
                });
            }
        }
    }

    private static void AddProps(List<MeshFileEntry> rows, string package, ExploreSourceLifetime owner, HashSet<uint> seen,
        CancellationToken token)
    {
        if (owner.OpenFolderArchive(package, token, ".ps3", ArchiveAssetType.Pak) is not { } backend)
        {
            return;
        }
        foreach (var source in ProvingGroundPs3PropSource.FindModels(backend, token))
        {
            var key = source.Entry.PakFullNameChecksum;
            if (!seen.Contains(key) && MeshConverterTabFileScanner.ScanFile(source, token) is { IsProvingGroundPs3Prop: true } row)
            {
                rows.Add(row);
                seen.Add(key);
            }
        }
    }

    // The retail install duplicates the admitted zones and prop packages under DATA/COMPRESSED/PS3.
    // Use the same identity for both copies so the compressed one can serve as a fallback.
    private static string PackageIdentity(string package)
    {
        var path = Path.GetFullPath(package);
        var directory = new FileInfo(path).Directory;
        var name = Path.GetFileName(path);
        if (directory is { Parent: { Name: var platform, Parent: { Name: var compressed, Parent: { } data } } } &&
            platform.Equals("PS3", StringComparison.OrdinalIgnoreCase) &&
            compressed.Equals("COMPRESSED", StringComparison.OrdinalIgnoreCase) &&
            data.Name.Equals("DATA", StringComparison.OrdinalIgnoreCase) &&
            ((directory.Name.Equals("ZONES", StringComparison.OrdinalIgnoreCase) &&
              ProvingGroundPs3ParkSource.TryGetRegion(name, out _, out _)) ||
             (directory.Name.Equals("PAK", StringComparison.OrdinalIgnoreCase) && ProvingGroundPs3PropSource.IsPackage(name))))
        {
            return Path.Combine(data.FullName, directory.Name, name);
        }
        return path;
    }
}
