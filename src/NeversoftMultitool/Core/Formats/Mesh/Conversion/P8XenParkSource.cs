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

    private sealed record Profile(string Name, string Zone, uint SceneKey, uint TextureKey)
    {
        internal string Package { get; } = Zone + ".pak.xen";
    }

    internal static bool IsPackage(string fileName) =>
        FindProfile(fileName) is not null;

    /// <summary>Finds a candidate path. The archive table still has to establish ownership.</summary>
    internal static string? FindPackage(string input) => FindCandidates(input).FirstOrDefault().Path;

    /// <summary>Returns occupied exact retail profiles and closes each archive before continuing.</summary>
    internal static IReadOnlyList<XenParkListing> FindCatalog(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindExpandedPackage(input) is { } expanded)
        {
            var main = TryOpenOwned(expanded, token, input);
            using var owner = main?.Backend.FileSystem;
            return main is null || FindProfile(expanded) is not { } profile
                ? [] : [new XenParkListing(profile.Name, profile.Zone, expanded, main.EntryName)];
        }

        var parks = new List<XenParkListing>();
        var seen = new HashSet<Profile>();
        foreach (var (profile, path) in FindCandidates(input))
        {
            token.ThrowIfCancellationRequested();
            if (seen.Contains(profile) || TryOpenOwned(path, token) is not { } main)
            {
                continue;
            }
            using var archive = main.Backend.FileSystem;
            parks.Add(new XenParkListing(profile.Name, profile.Zone, path, main.EntryName));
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
        GetDisplayName(source, token) is not null;

    internal static string? GetDisplayName(AssetSource source, CancellationToken token,
        ReadOnlyMemory<byte> sceneBytes = default)
    {
        if (source is ArchiveAssetSource archive)
        {
            return ReferenceEquals(FindMain(archive.Backend, token)?.Entry, archive.Entry)
                ? FindProfile(archive.Backend.ArchivePath)?.Name : null;
        }

        var main = TryOpenExpanded(source, token, sceneBytes);
        using var owner = main?.Backend.FileSystem;
        return main is null ? null : FindProfile(main.Backend.ArchivePath)?.Name;
    }

    /// <summary>Finds the original sibling package for a scene in its named extraction folder.</summary>
    internal static string? FindExpandedPackage(string path)
    {
        if (!path.EndsWith(".mdl.xen", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return null;
        }

        var extraction = new FileInfo(path).Directory;
        return extraction?.Parent is { } parent && FindProfile(extraction.Name + ".xen") is { } profile
            ? FileSystemAssetSource.FindRelativeFile(parent.FullName, profile.Package) : null;
    }

    /// <summary>Transfers the original package owner after the selected file matches its exact main entry.</summary>
    internal static ArchiveAssetSource? TryOpenExpanded(AssetSource source, CancellationToken token,
        ReadOnlyMemory<byte> sceneBytes = default)
    {
        token.ThrowIfCancellationRequested();
        return source is FileSystemAssetSource file && FindExpandedPackage(file.FileSystemPath) is { } package
            ? TryOpenOwned(package, token, file.FileSystemPath, sceneBytes) : null;
    }

    /// <summary>Transfers the original package owner to the caller together with its main scene.</summary>
    internal static ArchiveAssetSource? TryOpen(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindExpandedPackage(input) is { } package)
        {
            return TryOpenOwned(package, token, input);
        }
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

    private static ArchiveAssetSource? TryOpenOwned(string path, CancellationToken token, string? selected = null,
        ReadOnlyMemory<byte> sceneBytes = default)
    {
        if (ArchiveAssetBackend.TryOpen(path) is not { } backend)
        {
            return null;
        }
        try
        {
            if (FindMain(backend, token) is { } main &&
                (selected is null || MatchesExpanded(main, selected, sceneBytes.Span, token)))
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

    private static bool MatchesExpanded(ArchiveAssetSource main, string selected, ReadOnlySpan<byte> sceneBytes,
        CancellationToken token)
    {
        var package = main.Backend.ArchivePath;
        var folder = Path.GetDirectoryName(package)!;
        var relative = Path.GetFileNameWithoutExtension(package) + "/" + main.Entry.FullName;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(FileSystemAssetSource.FindRelativeFile(folder, relative), Path.GetFullPath(selected), comparison))
        {
            return false;
        }

        using var loose = sceneBytes.IsEmpty ? File.OpenRead(selected) : null;
        if ((loose?.Length ?? sceneBytes.Length) != main.Entry.Size)
        {
            return false;
        }

        using var packed = main.OpenRead(token);
        Span<byte> looseBuffer = stackalloc byte[8192];
        Span<byte> packedBuffer = stackalloc byte[8192];
        var remaining = main.Entry.Size;
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = (int)Math.Min(looseBuffer.Length, remaining);
            if (loose is null)
            {
                sceneBytes[..count].CopyTo(looseBuffer);
                sceneBytes = sceneBytes[count..];
            }
            else
            {
                loose.ReadExactly(looseBuffer[..count]);
            }
            packed.ReadExactly(packedBuffer[..count]);
            if (!looseBuffer[..count].SequenceEqual(packedBuffer[..count]))
            {
                return false;
            }
            remaining -= count;
        }
        return (loose is null || loose.ReadByte() == -1) && packed.ReadByte() == -1;
    }
}
