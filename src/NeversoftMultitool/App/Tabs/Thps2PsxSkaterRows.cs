// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool;

/// <summary>Pairs the retail PlayStation roster with the default outfit in that installation.</summary>
internal static class Thps2PsxSkaterRows
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static bool IsExecutable(string name) => Names.Equals(name, Thps2PsxRoster.ExecutableName);

    internal static void AddInstall(string executable, string folder, ExploreSourceLifetime owner,
        List<MeshFileEntry> rows, CancellationToken token)
    {
        var roster = ReadRoster(executable, token);
        if (roster.Count == 0) return;
        var install = Path.GetDirectoryName(executable)!;
        var discPath = FileSystemAssetSource.FindRelativeFile(install, Thps2PsxInstall.DiscName);
        ArchiveAssetBackend? disc = null;
        var triedDisc = false;
        // The normal Models scan has already parsed loose PSX files. Reuse its row and original relative path.
        var existing = rows.Where(row => row.IsPsx && row.Source.FileSystemPath is not null)
            .ToDictionary(row => row.FilePath, StringComparer.Ordinal);
        foreach (var skater in roster)
        {
            token.ThrowIfCancellationRequested();
            var loose = Thps2PsxInstall.FindLoose(install, skater);
            if (loose is not null && existing.TryGetValue(loose, out var row) && Attach(row, skater))
                continue;
            if (loose is not null && !existing.ContainsKey(loose) &&
                TryAdd(new FileSystemAssetSource(loose), loose, skater)) continue;
            if (!triedDisc && discPath is not null)
            {
                disc = owner.OpenFolderArchive(discPath, token, ".wad", ArchiveAssetType.Wad);
                triedDisc = true;
            }
            if (Thps2PsxInstall.FindMember(disc, skater) is { } source)
                TryAdd(source, source.DisplayName, skater);
        }

        bool TryAdd(AssetSource source, string path, Thps2PsxRoster.Entry skater)
        {
            var row = MeshConverterTabFileScanner.ScanPsxFile(source, path, folder);
            if (row is null || !Attach(row, skater)) return false;
            rows.Add(row);
            return true;
        }
    }

    internal static void ApplyDisc(ArchiveAssetBackend disc, IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        if (disc.FileSystem.Parent is not null || disc.Type != ArchiveAssetType.Wad ||
            !Names.Equals(Path.GetFileName(disc.ArchivePath), Thps2PsxInstall.DiscName)) return;
        var roster = ReadBeside(Path.GetDirectoryName(disc.ArchivePath)!, token);
        if (roster.Count == 0) return;
        var byFile = roster.ToDictionary(skater => skater.GameplayFile, Names);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Source is ArchiveAssetSource archive && ReferenceEquals(archive.Backend, disc) &&
                byFile.TryGetValue(row.FileName, out var skater) &&
                ReferenceEquals(Thps2PsxInstall.FindMember(disc, skater)?.Entry, archive.Entry))
                Attach(row, skater);
        }
    }

    internal static void ApplySingle(MeshFileEntry row, CancellationToken token)
    {
        if (!row.IsPsx || !row.PsxIsSuperModel) return;
        if (row.Source is ArchiveAssetSource archive)
        {
            ApplyDisc(archive.Backend, [row], token);
            return;
        }
        if (row.Source.FileSystemPath is not { } file) return;
        var directory = new FileInfo(file).Directory!;
        var roster = ReadBeside(directory.FullName, token);
        if (roster.Count == 0 && Names.Equals(directory.Name, "CD") && directory.Parent is { } parent)
            roster = ReadBeside(parent.FullName, token);
        var skater = roster.FirstOrDefault(candidate => Names.Equals(candidate.GameplayFile, row.FileName));
        if (skater is not null) Attach(row, skater);
    }

    private static bool Attach(MeshFileEntry row, Thps2PsxRoster.Entry skater)
    {
        if (!row.IsPsx || !row.PsxIsSuperModel || row.ObjectCount != 19) return false;
        row.Thps2PsxSkater = skater;
        return true;
    }

    private static IReadOnlyList<Thps2PsxRoster.Entry> ReadBeside(string directory, CancellationToken token)
        => FileSystemAssetSource.FindRelativeFile(directory, Thps2PsxRoster.ExecutableName) is { } exe
            ? ReadRoster(exe, token) : [];

    private static IReadOnlyList<Thps2PsxRoster.Entry> ReadRoster(string executable, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return Thps2PsxInstall.ReadRoster(executable, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return [];
        }
    }
}
