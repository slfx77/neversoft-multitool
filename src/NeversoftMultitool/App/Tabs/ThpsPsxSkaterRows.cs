// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool;

/// <summary>Pairs each retail PlayStation roster entry with its own install's model, deck and front-end bank.</summary>
internal static class ThpsPsxSkaterRows
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static void AddFolder(string folder, IEnumerable<string> executables, ThpsPsxInstallDiscs discs,
        List<MeshFileEntry> rows, CancellationToken token)
    {
        var existing = rows.Where(row => row.IsPsx && row.Source.FileSystemPath is not null)
            .ToLookup(row => Path.GetFullPath(row.FilePath), Names);
        var installs = executables.Select(path => Path.GetDirectoryName(Path.GetFullPath(path))!).ToHashSet(Names);
        foreach (var install in installs)
        {
            token.ThrowIfCancellationRequested();
            if (ThpsPsxInstall.FindExecutable(install) is { } executable)
                AddInstall(executable, includeDisc: true);
        }
        var selected = new DirectoryInfo(folder);
        if (!installs.Contains(selected.FullName) && Names.Equals(selected.Name, "CD") && selected.Parent is { } parent &&
            ThpsPsxInstall.FindExecutable(parent.FullName) is { } nearby)
            AddInstall(nearby, includeDisc: false);

        void AddInstall(string executable, bool includeDisc)
        {
            var install = Path.GetDirectoryName(executable)!;
            foreach (var skater in ReadRoster(executable, token))
            {
                var row = Resolve(install, folder, skater, includeDisc ? discs : null, token, existing);
                if (row != null && (row.Source.FileSystemPath is not { } path || !existing.Contains(path)))
                    rows.Add(row);
            }
        }
    }

    // A scan reuses its already parsed loose rows. A named command requests only its selected original.
    internal static MeshFileEntry? Resolve(string install, string folder, ThpsPsxRoster.Entry skater,
        ThpsPsxInstallDiscs? discs, CancellationToken token, ILookup<string, MeshFileEntry>? existing = null)
    {
        token.ThrowIfCancellationRequested();
        if (ThpsPsxInstall.FindLoose(install, skater) is { } path &&
            (discs is not null || Names.Equals(Path.GetDirectoryName(path), Path.GetFullPath(folder))))
        {
            var loose = existing?[path].FirstOrDefault() ??
                MeshConverterTabFileScanner.ScanPsxFile(new FileSystemAssetSource(path), path, folder);
            if (Attach(loose, skater)) return loose;
        }
        if (discs is null || ThpsPsxInstall.FindMember(discs.Open(install), skater) is not { } member)
            return null;
        var archived = MeshConverterTabFileScanner.ScanPsxFile(member, member.DisplayName, folder);
        return Attach(archived, skater) ? archived : null;
    }

    internal static void ApplyDisc(ArchiveAssetBackend disc, IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        if (disc.FileSystem.Parent is not null || disc.Type != ArchiveAssetType.Wad ||
            !Names.Equals(Path.GetFileName(disc.ArchivePath), ThpsPsxInstall.DiscName) ||
            ThpsPsxInstall.FindExecutable(Path.GetDirectoryName(disc.ArchivePath)!) is not { } executable) return;
        var byFile = ReadRoster(executable, token).ToDictionary(skater => skater.GameplayFile, Names);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Source is ArchiveAssetSource archive && ReferenceEquals(archive.Backend, disc) &&
                byFile.TryGetValue(row.FileName, out var skater) &&
                ReferenceEquals(ThpsPsxInstall.FindMember(disc, skater)?.Entry, archive.Entry))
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
        var executable = ThpsPsxInstall.FindExecutable(directory.FullName);
        if (executable is null && Names.Equals(directory.Name, "CD") && directory.Parent is { } parent)
            executable = ThpsPsxInstall.FindExecutable(parent.FullName);
        if (executable is null) return;
        var skater = ReadRoster(executable, token).FirstOrDefault(candidate => Names.Equals(candidate.GameplayFile, row.FileName));
        if (skater is not null && ThpsPsxInstall.IsLooseMember(Path.GetDirectoryName(executable)!, file, skater))
            Attach(row, skater);
    }

    private static bool Attach(MeshFileEntry? row, ThpsPsxRoster.Entry skater)
    {
        if (row is not { IsPsx: true, PsxIsSuperModel: true, ObjectCount: 19 }) return false;
        row.PsxSkater = skater;
        return true;
    }

    private static IReadOnlyList<ThpsPsxRoster.Entry> ReadRoster(string executable, CancellationToken token)
    {
        try
        {
            return ThpsPsxInstall.ReadRoster(executable, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return [];
        }
    }
}
