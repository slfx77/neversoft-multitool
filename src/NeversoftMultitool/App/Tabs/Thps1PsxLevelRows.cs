// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Park = NeversoftMultitool.Core.Formats.Mesh.Psx.Thps1PsxLevelCatalog.Entry;

namespace NeversoftMultitool;

internal static class Thps1PsxLevelRows
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static void AddFolder(string folder, IReadOnlyList<string> executables, ExploreSourceLifetime owner,
        List<MeshFileEntry> rows, CancellationToken token)
    {
        foreach (var executable in executables)
            AddInstall(executable, true);
        // An extracted CD folder has the PS-X executable one level above the assets.
        var directory = new DirectoryInfo(folder);
        if (Names.Equals(directory.Name, "CD") && directory.Parent is { } parent &&
            FileSystemAssetSource.FindRelativeFile(parent.FullName, Thps1PsxLevelCatalog.ExecutableName) is { } nearby)
            AddInstall(nearby, false);

        void AddInstall(string executable, bool includeDisc)
        {
            var catalog = Read(executable, token);
            if (catalog.Count == 0) return;
            var install = Path.GetDirectoryName(Path.GetFullPath(executable))!;
            var looseRows = rows.Where(row => row.IsPsx && row.Source.FileSystemPath is not null)
                .ToLookup(row => Path.GetFullPath(row.FilePath), Names);
            ArchiveAssetBackend? disc = null;
            var triedDisc = false;
            foreach (var park in catalog)
            {
                token.ThrowIfCancellationRequested();
                if (Thps1PsxLevelInstall.FindLoose(install, park) is { } path &&
                    looseRows[path].FirstOrDefault(Eligible) is { } loose)
                {
                    loose.Thps1PsxLevel = park;
                    loose.Thps1PsxMenuArtwork = LooseArtwork(path, park) ?? (includeDisc
                        ? Thps1PsxLevelInstall.FindDiscMember(OpenDisc(), park.MenuArtwork) : null);
                    continue;
                }
                if (!includeDisc) continue;
                if (Thps1PsxLevelInstall.FindMember(OpenDisc(), park) is not { } source) continue;
                var row = MeshConverterTabFileScanner.ScanPsxFile(source, source.DisplayName, "");
                if (row is null || !Eligible(row)) continue;
                row.Thps1PsxLevel = park;
                row.Thps1PsxMenuArtwork = Thps1PsxLevelInstall.FindDiscMember(source.Backend, park.MenuArtwork);
                rows.Add(row);
            }

            ArchiveAssetBackend? OpenDisc()
            {
                if (triedDisc) return disc;
                var wad = FileSystemAssetSource.FindRelativeFile(install, Thps1PsxLevelInstall.DiscName);
                disc = wad is null ? null : owner.OpenFolderArchive(wad, token, ".wad", ArchiveAssetType.Wad);
                triedDisc = true;
                return disc;
            }
        }
    }

    internal static void ApplyDisc(ArchiveAssetBackend disc, IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        if (disc.FileSystem.Parent is not null || disc.Type != ArchiveAssetType.Wad ||
            !Names.Equals(Path.GetFileName(disc.ArchivePath), Thps1PsxLevelInstall.DiscName)) return;
        var exe = FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(disc.ArchivePath)!,
            Thps1PsxLevelCatalog.ExecutableName);
        if (exe is null) return;
        var catalog = Read(exe, token);
        if (catalog.Count == 0) return;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (Eligible(row) && row.Source is ArchiveAssetSource archive && ReferenceEquals(archive.Backend, disc) &&
                Thps1PsxLevelCatalog.TryMatch(catalog, row.FileName, out var park) &&
                ReferenceEquals(Thps1PsxLevelInstall.FindMember(disc, park)?.Entry, archive.Entry))
            {
                row.Thps1PsxLevel = park;
                row.Thps1PsxMenuArtwork = Thps1PsxLevelInstall.FindDiscMember(disc, park.MenuArtwork);
            }
        }
    }

    internal static void ApplySingle(MeshFileEntry row, CancellationToken token)
    {
        if (!Eligible(row)) return;
        if (row.Source is ArchiveAssetSource archive)
        {
            ApplyDisc(archive.Backend, [row], token);
            return;
        }
        if (row.Source.FileSystemPath is not { } path) return;
        var directory = new FileInfo(path).Directory!;
        var exe = FileSystemAssetSource.FindRelativeFile(directory.FullName, Thps1PsxLevelCatalog.ExecutableName);
        if (exe is null && Names.Equals(directory.Name, "CD") && directory.Parent is { } parent)
            exe = FileSystemAssetSource.FindRelativeFile(parent.FullName, Thps1PsxLevelCatalog.ExecutableName);
        if (exe is not null && Thps1PsxLevelCatalog.TryMatch(Read(exe, token), row.FileName, out var park) &&
            Names.Equals(Path.GetFullPath(path), Thps1PsxLevelInstall.FindLoose(Path.GetDirectoryName(exe)!, park)))
        {
            row.Thps1PsxLevel = park;
            row.Thps1PsxMenuArtwork = LooseArtwork(path, park);
        }
    }

    private static AssetSource? LooseArtwork(string model, Park park) =>
        FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(model)!, park.MenuArtwork) is { } bmp
            ? new FileSystemAssetSource(bmp) : null;

    private static bool Eligible(MeshFileEntry row) =>
        row.IsPsx && !row.PsxIsSuperModel && row.PsxFormatRevision == PsxMeshFormatRevision.NeversoftV4 &&
        row.MeshCount > 0;

    private static IReadOnlyList<Park> Read(string exe, CancellationToken token)
    {
        try { return Thps1PsxLevelInstall.ReadCatalog(exe, token); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
