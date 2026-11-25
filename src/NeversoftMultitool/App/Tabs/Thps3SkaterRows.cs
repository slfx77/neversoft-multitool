using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool;

/// <summary>Expands the original THPS3 PS2 roster once per installation, without opening skater meshes.</summary>
internal static class Thps3SkaterRows
{
    internal enum Layout { Loose, UnpackedQb, QbPackage, Disc }
    internal sealed record Candidate(string Path, string Installation, Layout Layout);

    internal static Candidate? Classify(string file, string name)
    {
        if (Same(name, "SKATE4.WAD") && new FileInfo(file).Directory is { } parent)
        {
            return new Candidate(file, Path.Combine(parent.FullName, "SKATE4"), Layout.Disc);
        }
        if (!Same(name, Thps3SkaterInstall.ProfileName) && !Same(name, Thps3SkaterInstall.QbPre) &&
            !Same(name, Thps3SkaterInstall.GameWad)) return null;
        var directory = new FileInfo(file).Directory;
        if (directory is null) return null;
        if (Same(name, Thps3SkaterInstall.GameWad))
            return new Candidate(file, Path.Combine(directory.FullName, "SKATE3"), Layout.Disc);
        if (Same(name, Thps3SkaterInstall.QbPre))
            return new Candidate(file, (Same(directory.Name, "pre") ? directory.Parent : directory)?.FullName
                ?? directory.FullName, Layout.QbPackage);
        if (!Same(directory.Name, "scripts") || directory.Parent is not { } root) return null;
        if (Same(root.Name, "qb") && root.Parent is { Parent: { } install } pre && Same(pre.Name, "pre"))
            return new Candidate(file, install.FullName, Layout.UnpackedQb);
        return new Candidate(file, root.FullName, Layout.Loose);
    }

    internal static IEnumerable<MeshFileEntry> ScanFolder(IEnumerable<Candidate> candidates, string folder,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        foreach (var group in candidates.GroupBy(candidate => candidate.Installation, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            // An extracted disc can contain the loose roster, the unpacked QB PRE and the original disc archive.
            var candidate = group.OrderBy(item => item.Layout).ThenBy(item => item.Path, StringComparer.Ordinal).First();
            if (candidate.Layout == Layout.Loose && Thps4PcSkaterCatalog.Find(candidate.Path, token) is { } windows)
            {
                foreach (var actor in windows.Entries) yield return Thps4PcSkaterRows.Create(windows, actor, folder);
                continue;
            }
            if (Thps4Ps2ShopCatalog.FindSourcePath(candidate.Path) is not null)
            {
                var ps2Rows = Thps4Ps2SkaterRows.ReadFolder(candidate.Path, folder, owner, token) ?? [];
                if (ps2Rows.Count == 0 && candidate.Layout != Layout.Disc &&
                    group.FirstOrDefault(item => item.Layout == Layout.Disc) is { } disc)
                {
                    ps2Rows = Thps4Ps2SkaterRows.ReadFolder(disc.Path, folder, owner, token) ?? ps2Rows;
                }
                foreach (var row in ps2Rows)
                {
                    yield return row;
                }
                continue;
            }
            var source = Open(candidate, owner, token);
            if (source is null) continue;
            var relative = Path.GetRelativePath(folder, candidate.Path);
            if (source is ArchiveAssetSource archived)
            {
                relative += "::" + owner.GetReference(archived).Path;
            }
            foreach (var row in Read(source, relative, token)) yield return row;
        }
    }

    private static AssetSource? Open(Candidate candidate, ExploreSourceLifetime owner, CancellationToken token)
    {
        if (candidate.Layout is Layout.Loose or Layout.UnpackedQb) return new FileSystemAssetSource(candidate.Path);
        var archive = candidate.Layout == Layout.Disc
            ? owner.OpenFolderArchive(candidate.Path, token, ".wad", ArchiveAssetType.Wad)
            : owner.OpenFolderArchive(candidate.Path, token, ".pre", ArchiveAssetType.Pre, ArchiveAssetType.CompressedPre);
        return archive is null ? null : Thps3SkaterInstall.OpenArchiveProfile(archive, owner.OpenNested, token);
    }

    internal static AssetSource? FindArchiveProfile(ArchiveAssetBackend archive)
        => Thps3SkaterInstall.FindArchiveProfile(archive);

    internal static AssetSource? FindNestedProfile(ArchiveAssetBackend parent, ArchiveEntry member,
        ArchiveAssetBackend package)
        => Thps3SkaterInstall.FindNestedProfile(parent, member, package);

    private static bool Same(string left, string right)
        => left.Replace('\\', '/').TrimStart('/').Equals(right, StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<MeshFileEntry> Read(AssetSource source, string relative, CancellationToken token)
    {
        IReadOnlyList<Thps3ProProfile> roster;
        try
        {
            roster = Thps3ProRoster.Read(ScriptAssetParser.ParseQb(source, token), token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                         or FormatException or NotSupportedException or OverflowException)
        {
            return [];
        }
        return roster.Where(profile => !Same(profile.Id, "custom")).Select(profile => new MeshFileEntry
        {
            FileName = profile.DisplayName,
            FilePath = $"{source.DisplayName}::skaters/{profile.Id}",
            RelativePath = $"{relative}::skaters/{profile.Id}",
            Format = "THPS3 PS2 Skater",
            ObjectCount = 1,
            MeshCount = 0,
            Thps3SkaterId = profile.Id,
            Source = source
        }).ToArray();
    }
}
