// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves qualified retail Project 8 Xbox 360 parks from their original scene and texture keys.</summary>
internal static class P8XenParkSource
{
    internal const string Name = "Skate Park";
    internal const string Zone = "z_cretepark";
    internal const string PackageName = Zone + ".pak.xen";
    private const uint SceneType = 0x7EA7357B;
    private const uint TextureType = 0x8BFA5E8E;

    private static readonly string[] PackageDirectories = ["", "ZONES/", "COMPRESSED/ZONES/", "DATA/ZONES/", "DATA/COMPRESSED/ZONES/"];

    // The names are the selected level records' original labels in the retail script package.
    // LOD, multiplayer setup, menu and test packages are separate source roles.
    private static readonly Profile[] Profiles =
    [
        new(Name, Zone, 0x344C4166, 0x938D4534),
        new("Cartoon", "z_cartoon", 0x7DD3D71D, 0xDA12D34F),
        new("Capitol", "z_center", 0x5080FDAF, 0xF741F9FD),
        new("City Park", "z_citypark", 0xF8F44D9B, 0x5F3549C9),
        new("Factory", "z_factory", 0xA33AA75F, 0x04FBA30D),
        new("Funpark", "z_funpark", 0x8D0D01D2, 0x2ACC0580),
        new("Slums", "z_ghetto", 0x262CFA5A, 0x81EDFE08),
        new("Suburbia", "z_houses", 0x9E077C42, 0x39C67810),
        new("School", "z_inschool", 0xBFD92AA9, 0x18182EFB),
        new("School", "z_outschool", 0x2D68C9E0, 0x8AA9CDB2),
        new("Hilltop", "z_parking", 0xDDC88B37, 0x7A098F65),
        new("Main Street", "z_shops", 0x0875D0C9, 0xAFB4D49B),
        new("Z_Bedroom", "z_bedroom", 0xAB0B6E29, 0x0CCA6A7B),
        new("Z_Skateshop", "z_skateshop", 0x687DD86F, 0xCFBCDC3D),
        new("Z_Training", "z_training", 0x46DD005E, 0xE11C040C)
    ];

    internal sealed record Park(string Name, string Zone, string Package, string MemberName);

    private sealed record Profile(string Name, string Zone, uint SceneKey, uint TextureKey)
    {
        internal string Package { get; } = Zone + ".pak.xen";
    }

    internal static bool IsPackage(string fileName) =>
        FindProfile(fileName) is not null;

    /// <summary>Finds a candidate path. The archive table still has to establish ownership.</summary>
    internal static string? FindPackage(string input) => FindCandidates(input).FirstOrDefault().Path;

    /// <summary>Returns occupied exact retail profiles and closes each archive before continuing.</summary>
    internal static IReadOnlyList<Park> FindCatalog(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parks = new List<Park>();
        var seen = new HashSet<Profile>();
        foreach (var (profile, path) in FindCandidates(input))
        {
            token.ThrowIfCancellationRequested();
            if (seen.Contains(profile) || TryOpenOwned(path, token) is not { } main)
            {
                continue;
            }
            using var archive = main.Backend.FileSystem;
            parks.Add(new Park(profile.Name, profile.Zone, path, main.EntryName));
            seen.Add(profile);
        }
        return parks;
    }

    internal static bool HasOwnedPark(string input, CancellationToken token)
    {
        var original = TryOpen(input, token);
        using var owner = original?.Backend.FileSystem;
        return original is not null;
    }

    private static Profile? FindProfile(string path)
    {
        var fileName = Path.GetFileName(path);
        foreach (var profile in Profiles)
        {
            if (profile.Package.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return profile;
            }
        }
        return null;
    }

    private static IEnumerable<(Profile Profile, string Path)> FindCandidates(string input)
    {
        if (File.Exists(input))
        {
            if (FindProfile(input) is { } profile)
            {
                yield return (profile, Path.GetFullPath(input));
            }
            yield break;
        }
        if (!Directory.Exists(input))
        {
            yield break;
        }
        foreach (var profile in Profiles)
        {
            foreach (var directory in PackageDirectories)
            {
                if (FileSystemAssetSource.FindRelativeFile(input, directory + profile.Package) is { } original)
                {
                    yield return (profile, original);
                }
            }
        }
    }

    /// <summary>Finds the original occurrence even when display paths collide with other records.</summary>
    internal static ArchiveAssetSource? FindMain(ArchiveAssetBackend backend, CancellationToken token) =>
        FindEntries(backend, token) is { } entries ? new ArchiveAssetSource(backend, entries.Scene) : null;

    internal static ArchiveAssetSource? FindTextureBank(AssetSource source, CancellationToken token)
    {
        if (source is ArchiveAssetSource archive && FindEntries(archive.Backend, token) is { } entries &&
            ReferenceEquals(entries.Scene, archive.Entry))
        {
            return new ArchiveAssetSource(archive.Backend, entries.Texture);
        }
        return null;
    }

    private static (ArchiveEntry Scene, ArchiveEntry Texture)? FindEntries(ArchiveAssetBackend backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.Parent is not null ||
            FindProfile(backend.ArchivePath) is not { } profile)
        {
            return null;
        }

        ArchiveEntry? scene = null;
        ArchiveEntry? texture = null;
        foreach (var entry in backend.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.PakFullNameChecksum == profile.SceneKey)
            {
                if (scene is not null || entry.PakTypeHash != SceneType || entry.PakParentChecksum != profile.TextureKey ||
                    entry.PakFlags != 0 ||
                    entry.InCompanion || entry.Size <= 0 || !entry.Name.EndsWith(".mdl.xen", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                scene = entry;
            }
            else if (entry.PakFullNameChecksum == profile.TextureKey)
            {
                if (texture is not null || entry.PakTypeHash != TextureType || entry.PakParentChecksum != 0 ||
                    entry.PakFlags != 0 || entry.InCompanion || entry.Size <= 0 ||
                    !entry.Name.EndsWith(".tex.xen", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                texture = entry;
            }
        }

        return scene is not null && texture is not null ? (scene, texture) : null;
    }

    internal static bool IsMain(AssetSource source, CancellationToken token) =>
        source is ArchiveAssetSource archive && ReferenceEquals(FindMain(archive.Backend, token)?.Entry, archive.Entry);

    internal static string? GetDisplayName(AssetSource source, CancellationToken token) =>
        source is ArchiveAssetSource archive && IsMain(archive, token)
            ? FindProfile(archive.Backend.ArchivePath)?.Name
            : null;

    /// <summary>Transfers the original package owner to the caller together with its main scene.</summary>
    internal static ArchiveAssetSource? TryOpen(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        foreach (var (_, path) in FindCandidates(input))
        {
            token.ThrowIfCancellationRequested();
            if (TryOpenOwned(path, token) is { } main)
            {
                return main;
            }
        }
        return null;
    }

    private static ArchiveAssetSource? TryOpenOwned(string path, CancellationToken token)
    {
        if (ArchiveAssetBackend.TryOpen(path) is not { } backend)
        {
            return null;
        }
        try
        {
            if (FindMain(backend, token) is { } main)
            {
                return main;
            }
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [new ExploreArchiveOwner(backend.FileSystem)], nameof(P8XenParkSource));
            throw;
        }
        backend.FileSystem.Dispose();
        return null;
    }
}
