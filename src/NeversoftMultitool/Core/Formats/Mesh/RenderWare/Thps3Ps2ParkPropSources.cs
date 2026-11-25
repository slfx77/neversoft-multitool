// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Resolves only the authored world's adjacent rigid-object DFF in the same runtime source.</summary>
internal static class Thps3Ps2ParkPropSources
{
    /// <summary>
    ///     Returns a borrowed adjacent DFF for an already admitted level. The caller
    ///     consumes it while retaining the main source; this lookup opens no payload
    ///     or archive and never searches another package, extraction or basename.
    /// </summary>
    /// <exception cref="OperationCanceledException">The caller cancelled lookup.</exception>
    internal static AssetSource? Find(AssetSource main, Thps3Ps2LevelManifest.Entry level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var logical = AssetSource.NormalizeRelativeCompanionPath(level.LevelAssetPath);
            if (logical is null || logical.Split('/') is not [var root, _, var name] ||
                !Thps3Ps2ParkPaths.Same(root, "Levels") || !Thps3Ps2ParkPaths.Same(Path.GetExtension(name), ".bsp"))
            {
                return null;
            }
            var adjacent = Path.ChangeExtension(logical, ".dff").Replace('\\', '/');
            if (main is ArchiveAssetSource archive)
            {
                if (!IsRuntimePackage(archive.Backend) ||
                    !Thps3Ps2ParkPaths.Same(archive.Entry.FullName.Replace('\\', '/').TrimStart('/'), logical) ||
                    !ReferenceEquals(Thps3Ps2LevelPackages.FindUnique(archive.Backend.Entries, logical), archive.Entry))
                {
                    return null;
                }
                var member = Thps3Ps2LevelPackages.FindUnique(archive.Backend.Entries, adjacent);
                token.ThrowIfCancellationRequested();
                return member is null ? null : new ArchiveAssetSource(archive.Backend, member);
            }
            if (main.FileSystemPath is not { } path || Thps3Ps2ParkPaths.DataForAsset(path) is not { } data)
            {
                return null;
            }

            var relative = Path.GetRelativePath(data, Path.GetFullPath(path)).Replace('\\', '/');
            var parts = relative.Split('/');
            if (parts.Length != 5 || !Thps3Ps2ParkPaths.Same(parts[0], "pre") ||
                !Thps3Ps2ParkPaths.Same(string.Join('/', parts, 2, 3), logical) ||
                !Thps3Ps2ParkPaths.SameFile(FileSystemAssetSource.FindRelativeFile(data, relative), Path.GetFullPath(path)))
            {
                return null;
            }
            var found = FileSystemAssetSource.FindRelativeFile(data, $"pre/{parts[1]}/{adjacent}");
            token.ThrowIfCancellationRequested();
            return found is null ? null : new FileSystemAssetSource(found);
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return null;
        }
    }

    private static bool IsRuntimePackage(ArchiveAssetBackend backend)
    {
        if (backend.Type is not (ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre))
        {
            return false;
        }
        if (backend.FileSystem.Parent is { Parent: null, Type: ArchiveAssetType.Wad } parent)
        {
            var prefix = parent.DisplayPath + "::";
            return Thps3Ps2ParkPaths.Same(Path.GetFileName(parent.ContainerPath), Thps3Ps2ParkPaths.Disc) &&
                backend.DisplayPath.StartsWith(prefix, StringComparison.Ordinal) &&
                Thps3Ps2LevelPackages.IsPackagedPre(backend.DisplayPath[prefix.Length..].Replace('\\', '/').TrimStart('/'));
        }
        var directory = new FileInfo(backend.ArchivePath).Directory;
        return backend.FileSystem.Parent is null && directory?.Parent is { } data &&
            Thps3Ps2ParkPaths.Same(directory.Name, "pre") && Thps3Ps2ParkPaths.Same(data.Name, "SKATE3");
    }
}
