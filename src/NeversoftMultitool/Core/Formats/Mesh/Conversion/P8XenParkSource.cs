// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves the retail Project 8 Xbox 360 Skate Park from its original scene and texture keys.</summary>
internal static class P8XenParkSource
{
    internal const string Name = "Skate Park";
    internal const string Zone = "z_cretepark";
    internal const string PackageName = Zone + ".pak.xen";
    private const uint SceneType = 0x7EA7357B;
    private const uint SceneKey = 0x344C4166;
    private const uint TextureType = 0x8BFA5E8E;
    private const uint TextureKey = 0x938D4534;

    internal static bool IsPackage(string fileName) =>
        Path.GetFileName(fileName).Equals(PackageName, StringComparison.OrdinalIgnoreCase);

    internal static string? FindPackage(string input)
    {
        if (File.Exists(input))
        {
            return IsPackage(input) ? Path.GetFullPath(input) : null;
        }
        if (!Directory.Exists(input))
        {
            return null;
        }

        foreach (var prefix in new[] { "", "ZONES/", "COMPRESSED/ZONES/", "DATA/ZONES/", "DATA/COMPRESSED/ZONES/" })
        {
            if (FileSystemAssetSource.FindRelativeFile(input, prefix + PackageName) is { } original)
            {
                return original;
            }
        }
        return null;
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
        if (backend.Type != ArchiveAssetType.Pak || !IsPackage(backend.ArchivePath))
        {
            return null;
        }

        ArchiveEntry? scene = null;
        ArchiveEntry? texture = null;
        foreach (var entry in backend.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.PakFullNameChecksum == SceneKey)
            {
                if (scene is not null || entry.PakTypeHash != SceneType || entry.PakParentChecksum != TextureKey ||
                    entry.InCompanion || entry.Size <= 0 || !entry.Name.EndsWith(".mdl.xen", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                scene = entry;
            }
            else if (entry.PakFullNameChecksum == TextureKey)
            {
                if (texture is not null || entry.PakTypeHash != TextureType || entry.InCompanion || entry.Size <= 0)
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

    /// <summary>Transfers the original package owner to the caller together with its main scene.</summary>
    internal static ArchiveAssetSource? TryOpen(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindPackage(input) is not { } package)
        {
            return null;
        }

        var backend = ArchiveAssetBackend.TryOpen(package)
            ?? throw new InvalidDataException("The original Project 8 Xbox 360 park package could not be opened.");
        try
        {
            return FindMain(backend, token)
                ?? throw new InvalidDataException("The Project 8 Xbox 360 package does not contain the original Skate Park scene and texture bank.");
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [new ExploreArchiveOwner(backend.FileSystem)], nameof(P8XenParkSource));
            throw;
        }
    }
}
