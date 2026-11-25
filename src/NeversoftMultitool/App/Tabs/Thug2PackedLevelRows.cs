// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

/// <summary>Matches the original Xbox park packages to the Levels gallery.</summary>
internal static class Thug2PackedLevelRows
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    internal static void ApplyArchive(ArchiveAssetBackend backend, IEnumerable<MeshFileEntry> rows,
        CancellationToken token)
    {
        if (!Thug2XbxPackedParkCatalog.TryResolvePackage(backend, out var park, token) || park == null)
        {
            return;
        }
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Source is not ArchiveAssetSource member || !ReferenceEquals(member.Backend, backend))
            {
                continue;
            }
            if (ReferenceEquals(member.Entry, park.LevelSource.Entry))
            {
                row.Thug2XbxPark = park.Park;
            }
            else if (ReferenceEquals(member.Entry, park.SkySource.Entry))
            {
                row.IsThug2XbxParkComponent = true;
            }
        }
    }

    internal static void AddFolder(List<MeshFileEntry> rows, IReadOnlyList<string> scripts,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        if (scripts.Count == 0)
        {
            return;
        }
        var named = rows.Where(row => row.Thug2XbxPark is Thug2XbxParkCatalog.Park)
            .ToLookup(row => FindInstall(row.Source.FileSystemPath!), Paths);
        var physical = rows.Where(row => row.Format == "Xbox (THUG2)" && row.Source.FileSystemPath != null)
            .ToLookup(row => Path.GetFullPath(row.Source.FileSystemPath!), Paths);
        foreach (var script in scripts)
        {
            token.ThrowIfCancellationRequested();
            var data = new FileInfo(script).Directory?.Parent;
            if (data == null || !Paths.Equals(data.Name, "data"))
            {
                continue;
            }
            var represented = named[data.FullName].Select(row => row.Thug2XbxPark!.LevelStem).ToHashSet(Paths);
            foreach (var park in Thug2XbxPackedParkCatalog.Read(script, represented, token))
            {
                token.ThrowIfCancellationRequested();
                ArchiveAssetBackend? backend;
                try
                {
                    backend = owner.OpenFolderArchive(park.ScenePackagePath, token, ".prx", ArchiveAssetType.CompressedPre);
                }
                catch (Exception error) when (error is (IOException or InvalidDataException or UnauthorizedAccessException)
                                              && ArchiveFileSystem.IsUnmarkedInputFailure(error))
                {
                    // A package removed during the scan cannot supply its park.
                    continue;
                }
                if (backend == null || Thug2XbxPackedParkCatalog.FindMain(park, backend, token) is not { } main)
                {
                    continue;
                }
                var row = MeshConverterTabFileScanner.ScanXbxSceneFile(main, main.DisplayName, "");
                token.ThrowIfCancellationRequested();
                if (row == null)
                {
                    continue;
                }
                row.Thug2XbxPark = park;
                rows.Add(row);

                var extraction = Path.ChangeExtension(park.ScenePackagePath, null)!;
                HideExtractedComponent(park.SceneMemberPath);
                HideExtractedComponent(park.SkyMemberPath);

                void HideExtractedComponent(string member)
                {
                    var path = Path.Combine(extraction, member.Replace('\\', Path.DirectorySeparatorChar)
                        .Replace('/', Path.DirectorySeparatorChar));
                    foreach (var raw in physical[path])
                    {
                        if (raw.Thug2XbxPark == null)
                        {
                            raw.IsThug2XbxParkComponent = true;
                        }
                    }
                }
            }
        }
    }

    private static string? FindInstall(string scene) =>
        Thug2XbxParkCatalog.FindManifest(scene) is { } manifest
            ? Thug2XbxParkCatalog.FindDataDirectory(manifest) : null;
}
