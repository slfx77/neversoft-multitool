using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Resolves the THPS3 PS2 male skater's ground idle within its loose or packed game layout.</summary>
internal static class Thps3SkaterIdleSource
{
    internal const string ClipName = "skater_m_Idle";
    private const string ClipFile = ClipName + ".ska";
    private const string AnimationEntry = "anims/skater_m/" + ClipFile;
    private const string ModelEntry = "models/skater_m/skater_m.skn";
    private const string AnimationPre = "pre/anims.pre";
    private const string ModelPre = "pre/cas_male.pre";

    internal static AssetSource? Resolve(AssetSource model, AssetSource? archiveIdle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (model is FileSystemAssetSource file && IsPath(file.EntryName, "skater_m.skn"))
        {
            if (file.FindRelativeCompanionPath(ClipFile) is { } beside)
            {
                return new FileSystemAssetSource(beside);
            }
            var folder = new FileInfo(file.FileSystemPath).Directory;
            var layoutRoot = folder?.Parent?.Parent;
            if (layoutRoot is null ||
                !IsPath(Path.GetRelativePath(layoutRoot.FullName, Path.GetFullPath(file.FileSystemPath)), ModelEntry))
            {
                return null;
            }
            if (IsPath(layoutRoot.Name, "SKATE3"))
                return ResolvePhysicalSibling(Path.Combine(layoutRoot.FullName, model.EntryName), "pre/", token);
            return layoutRoot.Parent is { } pre && IsPath(pre.Name, "pre") &&
                   (IsPath(layoutRoot.Name, "cas_male") || IsPath(layoutRoot.Name, "cas_male_fe"))
                ? ResolvePhysicalSibling(Path.Combine(pre.FullName, layoutRoot.Name + ".pre"), "", token) : null;
        }
        if (model is not ArchiveAssetSource archived || !IsPath(archived.Entry.FullName, ModelEntry))
        {
            return null;
        }
        var container = archived.Backend.FileSystem;
        if (archiveIdle is ArchiveAssetSource idle && IsNestedMember(idle.Backend, AnimationPre) &&
            IsPath(idle.Entry.FullName, AnimationEntry) && idle.Backend.FileSystem.Parent is { } wad &&
            (ReferenceEquals(container, wad) || ReferenceEquals(container.Parent, wad) &&
                (IsNestedMember(archived.Backend, ModelPre) || IsNestedMember(archived.Backend, "pre/cas_male_fe.pre"))))
        {
            return idle;
        }
        var name = Path.GetFileName(container.ContainerPath);
        return container.Parent is null && (IsPath(name, "cas_male.pre") || IsPath(name, "cas_male_fe.pre"))
            ? ResolvePhysicalSibling(container.ContainerPath, "", token)
            : null;
    }

    // The WAD scan already opened both PREs. Borrow the clip from that exact source generation.
    internal static AssetSource? FindNestedIdle(ArchiveAssetBackend parent, ArchiveEntry member,
        ArchiveAssetBackend nested)
    {
        if (parent.Type != ArchiveAssetType.Wad || !IsPath(member.FullName, AnimationPre) ||
            !ReferenceEquals(member, UniqueEntry(parent, AnimationPre)))
        {
            return null;
        }
        return UniqueEntry(nested, AnimationEntry) is { } entry ? new ArchiveAssetSource(nested, entry) : null;
    }

    private static AssetSource? ResolvePhysicalSibling(string ownerPath, string prefix, CancellationToken token)
    {
        var source = new FileSystemAssetSource(ownerPath);
        if (source.FindRelativeCompanionPath(prefix + "anims/" + AnimationEntry) is { } loose)
        {
            return new FileSystemAssetSource(loose);
        }
        if (source.FindRelativeCompanionPath(prefix + "anims.pre") is not { } prePath)
        {
            return null;
        }
        token.ThrowIfCancellationRequested();
        var archive = ArchiveAssetBackend.TryOpen(prePath);
        if (archive is null) return null;
        using var owner = archive.FileSystem;
        if (UniqueEntry(archive, AnimationEntry) is not { } entry) return null;
        token.ThrowIfCancellationRequested();
        var data = archive.ReadEntryBytes(entry);
        token.ThrowIfCancellationRequested();
        return new BufferedAssetSource($"{prePath}::{entry.FullName}", ClipFile, data);
    }

    private static ArchiveEntry? UniqueEntry(ArchiveAssetBackend backend, string relativePath)
    {
        var basename = relativePath[(relativePath.LastIndexOf('/') + 1)..];
        var matches = backend.FindAllByName(basename).Where(entry => IsPath(entry.FullName, relativePath))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool IsNestedMember(ArchiveAssetBackend backend, string name)
        => backend.FileSystem.Parent is { } parent &&
           backend.DisplayPath.StartsWith(parent.DisplayPath + "::", StringComparison.Ordinal) &&
           IsPath(backend.DisplayPath[(parent.DisplayPath.Length + 2)..], name);

    private static bool IsPath(string value, string expected)
        => value.Replace('\\', '/').TrimStart('/').Equals(expected, StringComparison.OrdinalIgnoreCase);
}
