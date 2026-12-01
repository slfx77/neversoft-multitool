// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool;

/// <summary>Names the existing character rows without replacing their original model sources.</summary>
internal static class PsxSpiderManCharacterRows
{
    private static StringComparer Paths => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static void ApplySingle(MeshFileEntry row, CancellationToken token)
    {
        if (row is not { IsPsx: true, PsxIsSuperModel: true })
        {
            return;
        }

        if (row.Source is ArchiveAssetSource archive)
        {
            ApplyDisc(archive.Backend, [row], token);
            return;
        }

        if (row.Source.FileSystemPath is { } physical)
        {
            var directory = new FileInfo(physical).Directory;
            if (directory is { Parent: { } install } && directory.Name.Equals("CD", StringComparison.OrdinalIgnoreCase))
            {
                _ = ApplyLoose(install.FullName, [row], token);
            }
        }
    }

    internal static void ApplyFolder(string folder, IEnumerable<string> files, ThpsPsxInstallDiscs discs,
        List<MeshFileEntry> rows, CancellationToken token)
    {
        var installs = files.Where(PsxSpiderManCharacterModels.IsRetailBoot)
            .Select(file => Path.GetDirectoryName(Path.GetFullPath(file))!).ToHashSet(Paths);
        var selected = new DirectoryInfo(folder);
        if (selected.Name.Equals("CD", StringComparison.OrdinalIgnoreCase) && selected.Parent is { } parent)
        {
            _ = ApplyLoose(parent.FullName, rows, token);
        }

        foreach (var install in installs)
        {
            token.ThrowIfCancellationRequested();
            var loose = ApplyLoose(install, rows, token);
            if (discs.Open(install) is not { } archive)
            {
                continue;
            }

            foreach (var model in PsxSpiderManCharacterModels.ReadArchive(archive, token))
            {
                if (loose.Contains(model.Identity.Id))
                {
                    continue;
                }
                var member = (ArchiveAssetSource)model.Source;
                var path = $"{archive.ArchivePath}::{member.Entry.FullName}";
                var row = MeshConverterTabFileScanner.ScanPsxFile(member, path, folder);
                if (Attach(row, model))
                {
                    rows.Add(row!);
                }
            }
        }
    }

    internal static void ApplyDisc(ArchiveAssetBackend archive, IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        var records = PsxSpiderManCharacterModels.ReadArchive(archive, token);
        if (records.Count == 0)
        {
            return;
        }

        var models = records.ToDictionary<PsxSpiderManCharacterModels.Model, ArchiveEntry>(
            model => ((ArchiveAssetSource)model.Source).Entry, ReferenceEqualityComparer.Instance);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Source is ArchiveAssetSource member && ReferenceEquals(member.Backend, archive) &&
                models.TryGetValue(member.Entry, out var model))
            {
                Attach(row, model);
            }
        }
    }

    private static HashSet<string> ApplyLoose(string install, IEnumerable<MeshFileEntry> rows, CancellationToken token)
    {
        var models = PsxSpiderManCharacterModels.ReadLoose(install, token);
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (models.Count == 0)
        {
            return matched;
        }
        var byPath = models.ToDictionary(model => Path.GetFullPath(model.Source.FileSystemPath!), Paths);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Source.FileSystemPath is { } physical && byPath.TryGetValue(Path.GetFullPath(physical), out var model) &&
                Attach(row, model))
            {
                matched.Add(model.Identity.Id);
            }
        }
        return matched;
    }

    private static bool Attach(MeshFileEntry? row, PsxSpiderManCharacterModels.Model model)
    {
        if (row is not { IsPsx: true, PsxIsSuperModel: true })
        {
            return false;
        }
        row.PsxCharacterBio = model.Identity;
        return true;
    }
}
