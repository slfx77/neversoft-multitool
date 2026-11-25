// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Retains the selected THPS3 PS2 roster and the original file or archive owners needed to use it.</summary>
internal sealed class Thps3SkaterInstall : IDisposable
{
    internal const string ProfileName = "skater_profile.qb";
    internal const string QbPre = "qb.pre";
    internal const string GameWad = "SKATE3.WAD";
    private const string GameHed = "SKATE3.HED";
    private const string GameExe = "SLUS_200.13";
    private const string ProfileMember = "scripts/" + ProfileName;
    private const string PackageMember = "pre/" + QbPre;

    private readonly MediaInputOwner _inputs;
    private readonly ExploreArchiveOccurrence? _profileOccurrence;
    private bool _retired;

    private Thps3SkaterInstall(AssetSource profile, IAsyncDisposable[] owners,
        ExploreArchiveOccurrence? profileOccurrence)
    {
        Profile = profile;
        _inputs = new MediaInputOwner(owners);
        _profileOccurrence = profileOccurrence;
    }

    internal AssetSource Profile { get; }

    /// <summary>Qualifies the selected profile by its retained original archive table and ancestor occurrences.</summary>
    /// <param name="source">The borrowed selected profile, with its original filesystem and entry object.</param>
    /// <returns>The root source URI, original logical path and exact occurrence token.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="ArgumentException">The source is not this owner's selected archive profile.</exception>
    /// <exception cref="InvalidOperationException">A captured leaf or ancestor name has changed.</exception>
    /// <exception cref="ObjectDisposedException">Retirement has begun, even if physical cleanup needs retry.</exception>
    internal AssetReference GetReference(ArchiveAssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ObjectDisposedException.ThrowIf(_retired, this);
        if (Profile is not ArchiveAssetSource profile || _profileOccurrence is null ||
            !ReferenceEquals(source.Backend.FileSystem, profile.Backend.FileSystem) ||
            !ReferenceEquals(source.Entry, profile.Entry))
        {
            throw new ArgumentException("The archive source is not this retained roster profile.", nameof(source));
        }
        return _profileOccurrence.GetReference(source.Entry);
    }

    /// <summary>Identifies the physical selection in the original disc or extracted layout without opening its contents.</summary>
    internal static string? FindRosterPath(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (Directory.Exists(path))
        {
            return FindFolder(path);
        }

        var directory = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        if (directory is null || !(Same(name, ProfileName) || Same(name, QbPre) || Same(name, GameWad) ||
                                   Same(name, GameHed) || Same(name, GameExe)) ||
            FileSystemAssetSource.FindRelativeFile(directory, name) is not { } selected)
        {
            return null;
        }

        if (Same(name, ProfileName) || Same(name, QbPre))
        {
            return selected;
        }

        return Same(name, GameExe) ? FindFolder(directory) : FindWad(directory);
    }

    private static string? FindFolder(string directory)
    {
        var isData = Same(Path.GetFileName(directory), "SKATE3");
        var roster = (isData ? FindExtracted(directory, string.Empty) : null) ??
                     FindExtracted(directory, "SKATE3/") ?? FindWad(directory);
        return roster ?? (isData && Path.GetDirectoryName(directory) is { } disc ? FindWad(disc) : null);
    }

    private static string? FindExtracted(string directory, string prefix) =>
        FileSystemAssetSource.FindRelativeFile(directory, prefix + ProfileMember) ??
        FileSystemAssetSource.FindRelativeFile(directory, prefix + "pre/qb/" + ProfileMember) ??
        FileSystemAssetSource.FindRelativeFile(directory, prefix + PackageMember);

    private static string? FindWad(string directory) =>
        FileSystemAssetSource.FindRelativeFile(directory, GameHed) is null
            ? null : FileSystemAssetSource.FindRelativeFile(directory, GameWad);

    /// <summary>Opens the selected source. A recognized archive must contain its own uniquely named profile.</summary>
    internal static Thps3SkaterInstall? TryOpen(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindRosterPath(input) is not { } path)
        {
            return null;
        }

        var owned = new List<IAsyncDisposable>(2);
        try
        {
            token.ThrowIfCancellationRequested();
            AssetSource profile;
            ExploreArchiveOccurrence? profileOccurrence = null;
            if (Same(Path.GetFileName(path), ProfileName))
            {
                profile = new FileSystemAssetSource(path);
                owned.Add(new ExploreArchiveOwner(profile.OpenRead(token)));
            }
            else
            {
                var root = ArchiveAssetBackend.TryOpen(path) ?? throw new InvalidDataException($"Cannot open THPS3 roster archive '{path}'.");
                owned.Add(new ExploreArchiveOwner(root.FileSystem));
                token.ThrowIfCancellationRequested();
                var rootOccurrence = new ExploreArchiveOccurrence(new ExploreArchiveEntryIndex(
                    new Uri(Path.GetFullPath(root.ArchivePath)).AbsoluteUri, root.Entries));
                profileOccurrence = rootOccurrence;
                profile = OpenArchiveProfile(root, (parent, member, cancellation) =>
                {
                    var child = parent.TryOpenNested(member, cancellation);
                    if (child is not null)
                    {
                        owned.Insert(0, new ExploreArchiveOwner(child.FileSystem));
                        profileOccurrence = new ExploreArchiveOccurrence(new ExploreArchiveEntryIndex(
                            rootOccurrence.Index.SourceId, child.Entries), rootOccurrence,
                            rootOccurrence.Index.GetOrdinal(member));
                    }
                    return child;
                }, token) ?? throw new InvalidDataException($"No unique THPS3 PS2 roster in '{path}'.");
            }
            token.ThrowIfCancellationRequested();
            return new Thps3SkaterInstall(profile, owned.ToArray(), profileOccurrence);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, owned.ToArray(), nameof(Thps3SkaterInstall));
            throw;
        }
    }

    internal static ArchiveAssetSource? OpenArchiveProfile(ArchiveAssetBackend root,
        Func<ArchiveAssetBackend, ArchiveEntry, CancellationToken, ArchiveAssetBackend?> openNested, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindArchiveProfile(root) is { } direct)
        {
            return direct;
        }
        if (root.Type != ArchiveAssetType.Wad || !Same(Path.GetFileName(root.ArchivePath), GameWad) ||
            UniqueMember(root, PackageMember) is not { } member)
        {
            return null;
        }
        var package = openNested(root, member, token);
        return package is null ? null : FindNestedProfile(root, member, package);
    }

    internal static ArchiveAssetSource? FindArchiveProfile(ArchiveAssetBackend archive)
    {
        if (archive.FileSystem.Parent is not null)
        {
            return null;
        }
        var name = Path.GetFileName(archive.ArchivePath);
        return (archive.Type == ArchiveAssetType.Wad && Same(name, GameWad) || IsPre(archive) && Same(name, QbPre))
            ? ProfileSource(archive) : null;
    }

    internal static ArchiveAssetSource? FindNestedProfile(ArchiveAssetBackend parent, ArchiveEntry member, ArchiveAssetBackend package)
    {
        if (parent.Type != ArchiveAssetType.Wad || !Same(Path.GetFileName(parent.ArchivePath), GameWad) ||
            !Same(member.FullName, PackageMember) || !IsPre(package) ||
            !ReferenceEquals(UniqueMember(parent, PackageMember), member))
        {
            return null;
        }
        return ProfileSource(package);
    }

    private static ArchiveAssetSource? ProfileSource(ArchiveAssetBackend archive) =>
        UniqueMember(archive, ProfileMember) is { } entry ? new ArchiveAssetSource(archive, entry) : null;

    private static ArchiveEntry? UniqueMember(ArchiveAssetBackend archive, string name)
    {
        var matches = archive.FindAllByName(name[(name.LastIndexOf('/') + 1)..])
            .Where(entry => Same(entry.FullName, name)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool IsPre(ArchiveAssetBackend archive) =>
        archive.Type is ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre;

    private static bool Same(string left, string right) =>
        left.Replace('\\', '/').TrimStart('/').Equals(right, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        _retired = true;
        AssetInputRetirement.RetireOwner(_inputs);
    }
}
