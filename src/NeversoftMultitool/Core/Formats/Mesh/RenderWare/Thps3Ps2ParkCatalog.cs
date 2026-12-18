// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using Paths = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2ParkPaths;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Named single-player parks, their runtime BSP owners and original US loading screens, in master-list order.</summary>
internal static class Thps3Ps2ParkCatalog
{
    internal sealed record Asset(string OwnerPath, string? PackageMember, string? MemberPath)
    {
        internal bool HasTextureDictionary { get; init; }
        internal bool HasStartupObjectFiles { get; init; }
    }
    internal sealed record Park(int MenuIndex, string Name, string LevelStem, Asset Main, Asset? Sky, Asset? Artwork)
    {
        internal Thps3Ps2ClipDistances? ClipDistances { get; init; }
        internal Asset? AlternativeMain { get; init; }
        internal Asset? AlternativeSky { get; init; }
        internal bool HasTextureDictionaries => Main.HasTextureDictionary && (Sky?.HasTextureDictionary ?? true);
    }

    internal static string? FindLooseSource(string input) => Paths.FindLooseSource(input);
    internal static string? FindDisc(string input) => Paths.FindDisc(input);

    internal static IReadOnlyList<Park> ReadLoose(string input, CancellationToken token = default) =>
        ReadLoose(input, out _, token);

    internal static IReadOnlyList<Park> ReadLoose(string input, out int authoredCount, CancellationToken token = default)
    {
        authoredCount = 0;
        token.ThrowIfCancellationRequested();
        try
        {
            if (FindLooseSource(input) is not { } source || Paths.DataForAsset(source) is not { } data ||
                Paths.DirectoryChild(data, "pre") is not { } pre || ReadManifest(source, token) is not { } qb ||
                !Thps3Ps2LevelManifest.TryParse(qb, true, out var entries))
            {
                return [];
            }
            // An explicitly selected redundant manifest must agree with the one used by the normal BSP importer.
            if (Paths.DefaultSource(data) is { } canonical && !Paths.SameFile(source, canonical) &&
                (ReadManifest(canonical, token) is not { } preferred ||
                 !Thps3Ps2LevelManifest.TryParse(preferred, true, out var original) || !entries.SequenceEqual(original)))
            {
                return [];
            }
            authoredCount = entries.Count;

            var expanded = new Thps3Ps2ParkIndex(entries);
            // The loose BSP composer requires a filesystem QB. A physical PRE uses its own supported manifest route.
            if (FileSystemAssetSource.FindRelativeFile(data, Paths.Manifest) != null ||
                FileSystemAssetSource.FindRelativeFile(data, "pre/qb/scripts/levels.qb") != null)
            {
                expanded.ReadExpanded(pre, token);
            }
            var packages = new Thps3Ps2ParkIndex(entries);
            try { packages.ReadPhysicalPackages(pre, token); }
            catch (Exception failure) when (OptionalFailure(failure)) { packages = new Thps3Ps2ParkIndex(entries); }

            var selected = Path.GetFullPath(input);
            var sceneOnly = File.Exists(selected) && Paths.Same(Path.GetExtension(selected), ".bsp");
            var packageOnly = File.Exists(selected) && Paths.Same(Path.GetExtension(selected), ".pre")
                && !Paths.Same(Path.GetFileName(selected), "qb.pre");
            var parks = new List<Park>();
            for (var index = 0; index < entries.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = entries[index];
                var hasLoose = expanded.TryPair(entry, out var main, out var sky);
                var hasPacked = packages.TryPair(entry, out var packagedMain, out var packagedSky);
                var preferPacked = hasPacked && !sceneOnly && packagedMain!.HasTextureDictionary &&
                    (packagedSky?.HasTextureDictionary ?? true) && (main?.HasTextureDictionary != true || sky?.HasTextureDictionary == false);
                var useLoose = hasLoose && !packageOnly && !preferPacked;
                if (!useLoose && !hasPacked)
                {
                    continue;
                }
                if (sceneOnly && (!useLoose || !Paths.SameFile(main!.OwnerPath, selected)))
                {
                    continue;
                }
                if (packageOnly && !Paths.SameFile(packagedMain!.OwnerPath, selected))
                {
                    continue;
                }
                var art = entry.ArtworkPath is { } image && FileSystemAssetSource.FindRelativeFile(data, image) is { } file
                    ? new Asset(file, null, null) : null;
                parks.Add(new Park(index, entry.DisplayName, Path.GetFileNameWithoutExtension(entry.LevelAssetPath),
                    useLoose ? main! : packagedMain!, useLoose ? sky : packagedSky, art)
                {
                    ClipDistances = entry.ClipDistances,
                    AlternativeMain = useLoose ? packagedMain : main,
                    AlternativeSky = useLoose ? packagedSky : sky
                });
            }
            return parks;
        }
        catch (Exception failure) when (OptionalFailure(failure)) { return []; }
    }

    /// <summary>Reads one borrowed WAD, skipping PRE payloads when indexing their member tables.</summary>
    internal static IReadOnlyList<Park> ReadArchive(ArchiveAssetBackend wad, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Paths.IsDisc(wad))
        {
            return [];
        }
        try
        {
            var manifest = Thps3Ps2LevelPackages.FindUnique(wad.Entries, Paths.Manifest);
            var qb = manifest is not null ? ScriptAssetParser.ParseQb(new ArchiveAssetSource(wad, manifest), token)
                : ReadNestedManifest(wad, token);
            if (qb is null || !Thps3Ps2LevelManifest.TryParse(qb, true, out var entries))
            {
                return [];
            }
            var packages = new Thps3Ps2ParkIndex(entries);
            packages.ReadDiscPackages(wad, token);
            var parks = new List<Park>();
            var path = Path.GetFullPath(wad.ArchivePath);
            for (var index = 0; index < entries.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = entries[index];
                if (!packages.TryPair(entry, out var main, out var sky))
                {
                    continue;
                }
                var art = entry.ArtworkPath is { } image && OptionalMember(wad, image) is { } photo
                    ? new Asset(path, null, Normalize(photo.FullName)) : null;
                parks.Add(new Park(index, entry.DisplayName, Path.GetFileNameWithoutExtension(entry.LevelAssetPath), main!, sky, art)
                {
                    ClipDistances = entry.ClipDistances
                });
            }
            return parks;
        }
        catch (Exception failure) when (OptionalFailure(failure)) { return []; }
    }

    /// <summary>Returns the exact loose file or a source borrowed from the caller's retained root and nested opener.</summary>
    internal static AssetSource? Resolve(Asset asset, ArchiveAssetBackend? owner,
        Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> openNested, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (asset.MemberPath is null)
        {
            return owner is null && asset.PackageMember is null && File.Exists(asset.OwnerPath)
                ? new FileSystemAssetSource(asset.OwnerPath) : null;
        }
        if (owner is null || owner.FileSystem.Parent is not null ||
            !Paths.SameFile(Path.GetFullPath(owner.ArchivePath), asset.OwnerPath))
        {
            return null;
        }
        var backend = owner;
        if (asset.PackageMember is { } package)
        {
            if (!Paths.IsDisc(owner) || !Thps3Ps2LevelPackages.IsPackagedPre(package) ||
                OptionalMember(owner, package) is not { } occurrence)
            {
                return null;
            }
            var child = openNested(owner, occurrence, token);
            if (child is null || !ReferenceEquals(child.FileSystem.Parent, owner.FileSystem) ||
                child.DisplayPath != owner.DisplayPath + "::" + occurrence.FullName ||
                child.Type is not (ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre))
            {
                return null;
            }
            backend = child;
        }
        else if (!(Paths.IsDisc(owner) || owner.Type is ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre))
        {
            return null;
        }
        var entry = OptionalMember(backend, asset.MemberPath);
        token.ThrowIfCancellationRequested();
        return entry is null ? null : new ArchiveAssetSource(backend, entry);
    }

    private static QbFile? ReadManifest(string path, CancellationToken token)
    {
        if (!Paths.Same(Path.GetExtension(path), ".pre"))
        {
            return ScriptAssetParser.ParseQb(new FileSystemAssetSource(path), token);
        }
        return ReadOwnedScript(ArchiveAssetBackend.TryOpen(path), Paths.Manifest, ScriptAssetParser.ParseQb, token);
    }

    private static QbFile? ReadNestedManifest(ArchiveAssetBackend wad, CancellationToken token)
    {
        if (Thps3Ps2LevelPackages.FindUnique(wad.Entries, Paths.PackedManifest) is not { } package)
        {
            return null;
        }
        return ReadOwnedScript(wad.TryOpenNested(package, token), Paths.Manifest, ScriptAssetParser.ParseQb, token);
    }

    internal static QbFile? ReadOwnedScript(ArchiveAssetBackend? package, string memberPath,
        Func<AssetSource, CancellationToken, QbFile> parse, CancellationToken token) =>
        ReadOwned(package, archive => Thps3Ps2LevelPackages.FindUnique(archive.Entries, memberPath) is { } entry
            ? parse(new ArchiveAssetSource(archive, entry), token) : null, token);

    /// <summary>Reads from an opened PRE package, then closes it.</summary>
    /// <param name="package">The package, or null.</param>
    /// <param name="read">Reads what is wanted from it.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>What was read, or null when there is no package or it is not a PRE.</returns>
    internal static T? ReadOwned<T>(ArchiveAssetBackend? package, Func<ArchiveAssetBackend, T?> read, CancellationToken token)
        where T : class
    {
        if (package is null)
        {
            return null;
        }
#pragma warning disable CA2000 // Retirement completes before publication or transfers the owner to the original failure.
        var owner = new MediaInputOwner(new ExploreArchiveOwner(package.FileSystem));
#pragma warning restore CA2000
        T? qb;
        try
        {
            token.ThrowIfCancellationRequested();
            qb = package.Type is ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre ? read(package) : null;
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [owner], nameof(Thps3Ps2ParkCatalog));
            throw;
        }
        try { AssetInputRetirement.RetireOwner(owner); }
        catch (Exception failure)
        {
            var pending = AssetInputRetirement.GetRetirement(failure, "Thps3Ps2ParkCatalog.Retirement",
                [[StreamingMediaProcess.RetirementDataKey]], []);
            failure.Data[StreamingMediaProcess.RetirementDataKey] = pending is null ? owner : new MediaInputOwner(pending, owner);
            throw;
        }
        token.ThrowIfCancellationRequested();
        return qb;
    }

    private static ArchiveEntry? OptionalMember(ArchiveAssetBackend archive, string path)
    {
        try { return Thps3Ps2LevelPackages.FindUnique(archive.Entries, path); }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>Locates a candidate at the same logical BSP path in the WAD or data root. The caller compares its contents.</summary>
    internal static Asset? FindDirectCounterpart(Asset runtime)
    {
        var member = runtime.MemberPath;
        if (member is null)
        {
            var folder = new FileInfo(runtime.OwnerPath).Directory;
            if (runtime.PackageMember is not null || folder?.Parent is not { } levels ||
                !Paths.Same(levels.Name, "Levels") || !Paths.Same(Path.GetExtension(runtime.OwnerPath), ".bsp"))
            {
                return null;
            }
            member = $"{levels.Name}/{folder.Name}/{Path.GetFileName(runtime.OwnerPath)}";
        }
        if (AssetSource.NormalizeRelativeCompanionPath(member) is not { } logical ||
            logical.Split('/') is not [var root, _, var name] || !Paths.Same(root, "Levels") ||
            !Paths.Same(Path.GetExtension(name), ".bsp"))
        {
            return null;
        }
        if (runtime.PackageMember is { } package)
        {
            return Paths.Same(Path.GetFileName(runtime.OwnerPath), Paths.Disc) &&
                AssetSource.NormalizeRelativeCompanionPath(package) is { } pre && Thps3Ps2LevelPackages.IsPackagedPre(pre)
                ? new Asset(runtime.OwnerPath, null, logical) : null;
        }
        if (runtime.MemberPath is not null && !Paths.Same(Path.GetExtension(runtime.OwnerPath), ".pre") ||
            Paths.DataForAsset(runtime.OwnerPath) is not { } data)
        {
            return null;
        }
        var path = FileSystemAssetSource.FindRelativeFile(data, logical);
        return path is null ? null : new Asset(path, null, null);
    }

    /// <summary>Locates the exact expanded spelling of a verified PRE member inside the same installation.</summary>
    internal static Asset? FindExpandedCounterpart(Asset packaged)
    {
        if (packaged.MemberPath is not { } member || !member.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var pre = packaged.PackageMember;
        string? data;
        if (pre != null)
        {
            var root = Path.GetDirectoryName(packaged.OwnerPath);
            data = root is null ? null : Paths.DirectoryChild(root, "SKATE3");
        }
        else
        {
            data = Paths.DataForAsset(packaged.OwnerPath);
            pre = "pre/" + Path.GetFileName(packaged.OwnerPath);
        }
        if (data is null || !Thps3Ps2LevelPackages.IsPackagedPre(pre))
        {
            return null;
        }
        var path = FileSystemAssetSource.FindRelativeFile(data, pre[..^4] + "/" + member);
        return path is null ? null : new Asset(path, null, null);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
    internal static bool OptionalFailure(Exception failure) => failure is (IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or OverflowException or FormatException or NotSupportedException)
        && ArchiveFileSystem.IsUnmarkedInputFailure(failure);
}
