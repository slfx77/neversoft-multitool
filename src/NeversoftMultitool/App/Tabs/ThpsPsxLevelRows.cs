// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Park = NeversoftMultitool.Core.Formats.Mesh.Psx.ThpsPsxLevelCatalog.Entry;

namespace NeversoftMultitool;

internal static class ThpsPsxLevelRows
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static void AddFolder(string folder, IEnumerable<string> executables, ThpsPsxInstallDiscs discs,
        List<MeshFileEntry> rows, CancellationToken token)
    {
        var directories = executables.Select(path => Path.GetDirectoryName(Path.GetFullPath(path))!)
            .ToHashSet(Names);
        foreach (var directory in directories)
        {
            if (ThpsPsxLevelInstall.FindExecutable(directory) is { } executable)
                AddInstall(executable, true);
        }
        // An extracted CD folder has the PS-X executable one level above the assets.
        var selected = new DirectoryInfo(folder);
        if (!directories.Contains(selected.FullName) && Names.Equals(selected.Name, "CD") &&
            selected.Parent is { } parent && ThpsPsxLevelInstall.FindExecutable(parent.FullName) is { } nearby)
            AddInstall(nearby, false);

        void AddInstall(string executable, bool includeDisc)
        {
            var catalog = Read(executable, token);
            if (catalog.Count == 0) return;
            var install = Path.GetDirectoryName(Path.GetFullPath(executable))!;
            var looseRows = rows.Where(row => row.IsPsx && row.Source.FileSystemPath is not null)
                .ToLookup(row => Path.GetFullPath(row.FilePath), Names);
            foreach (var park in catalog)
            {
                token.ThrowIfCancellationRequested();
                if (ThpsPsxLevelInstall.FindLoose(install, park) is { } path &&
                    looseRows[path].FirstOrDefault(Eligible) is { } loose)
                {
                    loose.ThpsPsxLevel = park;
                    loose.ThpsPsxMenuArtwork = LooseArtwork(path, park) ?? (includeDisc
                        ? ThpsPsxLevelInstall.FindDiscMember(discs.Open(install), park.MenuArtwork) : null);
                    continue;
                }
                if (!includeDisc) continue;
                if (ThpsPsxLevelInstall.FindMember(discs.Open(install), park) is not { } source) continue;
                var row = MeshConverterTabFileScanner.ScanPsxFile(source, source.DisplayName, "");
                if (row is null || !Eligible(row)) continue;
                row.ThpsPsxLevel = park;
                row.ThpsPsxMenuArtwork = ThpsPsxLevelInstall.FindDiscMember(source.Backend, park.MenuArtwork);
                rows.Add(row);
            }
        }
    }

    internal static void ApplyDisc(ArchiveAssetBackend disc, IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        if (disc.FileSystem.Parent is not null || disc.Type != ArchiveAssetType.Wad ||
            !Names.Equals(Path.GetFileName(disc.ArchivePath), ThpsPsxLevelInstall.DiscName)) return;
        var exe = ThpsPsxLevelInstall.FindExecutable(Path.GetDirectoryName(disc.ArchivePath)!);
        if (exe is null) return;
        var catalog = Read(exe, token);
        if (catalog.Count == 0) return;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (Eligible(row) && row.Source is ArchiveAssetSource archive && ReferenceEquals(archive.Backend, disc) &&
                ThpsPsxLevelCatalog.TryMatch(catalog, row.FileName, out var park) &&
                ReferenceEquals(ThpsPsxLevelInstall.FindMember(disc, park)?.Entry, archive.Entry))
            {
                row.ThpsPsxLevel = park;
                row.ThpsPsxMenuArtwork = ThpsPsxLevelInstall.FindDiscMember(disc, park.MenuArtwork);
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
        var exe = ThpsPsxLevelInstall.FindExecutable(directory.FullName);
        if (exe is null && Names.Equals(directory.Name, "CD") && directory.Parent is { } parent)
            exe = ThpsPsxLevelInstall.FindExecutable(parent.FullName);
        if (exe is not null && ThpsPsxLevelCatalog.TryMatch(Read(exe, token), row.FileName, out var park) &&
            Names.Equals(Path.GetFullPath(path), ThpsPsxLevelInstall.FindLoose(Path.GetDirectoryName(exe)!, park)))
        {
            row.ThpsPsxLevel = park;
            row.ThpsPsxMenuArtwork = LooseArtwork(path, park);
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
        try { return ThpsPsxLevelInstall.ReadCatalog(exe, token); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
