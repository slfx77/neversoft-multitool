// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains Skate Park's original PS3 scene and its exact paired VRAM and texture resources.</summary>
internal sealed class P8Ps3ParkSource : IDisposable
{
    internal const string Name = "Skate Park";
    internal const string PrimaryName = "z_cretepark.pak.ps3";
    private const string VramName = "z_cretepark_vram.pak.ps3";
    private const string OtherMainMarker = "P8Ps3ParkSource.OtherMain";
    private const uint SceneType = 0x7EA7357B;
    private const uint TextureType = 0x8BFA5E8E;
    private const uint GeometryVramType = 0x3C828389;
    private const uint TextureVramType = 0x1CD4C0A7;
    private static readonly uint ZoneKey = QbChecksum.HashLower("z_cretepark");
    private readonly MediaInputOwner _owner;

    private P8Ps3ParkSource(AssetSource main, AssetSource geometryVram, AssetSource textures,
        AssetSource textureVram, IAsyncDisposable[] owners)
    {
        Main = main;
        GeometryVram = geometryVram;
        Textures = textures;
        TextureVram = textureVram;
        _owner = new MediaInputOwner(owners);
    }

    internal AssetSource Main { get; }
    internal AssetSource GeometryVram { get; }
    internal AssetSource Textures { get; }
    internal AssetSource TextureVram { get; }

    /// <summary>Locates the exact primary package without parsing it or searching unrelated installations.</summary>
    internal static string? FindPrimaryPackage(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (Directory.Exists(path))
        {
            foreach (var prefix in new[] { "", "ZONES/", "DATA/ZONES/", "USRDIR/DATA/ZONES/", "PS3_GAME/USRDIR/DATA/ZONES/" })
            {
                if (FileSystemAssetSource.FindRelativeFile(path, prefix + PrimaryName) is { } package)
                {
                    return package;
                }
            }
            return null;
        }
        var parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return null;
        }
        if (Path.GetFileName(path).Equals(PrimaryName, StringComparison.OrdinalIgnoreCase))
        {
            return FileSystemAssetSource.FindRelativeFile(parent, PrimaryName);
        }
        if (!path.EndsWith(".mdl.ps3", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        for (var directory = new DirectoryInfo(parent); directory is not null; directory = directory.Parent)
        {
            if (directory.Name.Equals("z_cretepark.pak", StringComparison.OrdinalIgnoreCase))
            {
                return directory.Parent is { } owner
                    ? FileSystemAssetSource.FindRelativeFile(owner.FullName, PrimaryName) : null;
            }
        }
        return null;
    }

    /// <summary>Owns both physical packages; expanded inputs remain selected and retain read handles.</summary>
    internal static P8Ps3ParkSource? TryOpen(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (FindPrimaryPackage(input) is not { } package)
        {
            return null;
        }
        var selected = !Directory.Exists(input) && !SamePath(input, package)
            ? new FileSystemAssetSource(Path.GetFullPath(input)) : null;
        return Open(package, null, selected, token);
    }

    /// <summary>
    /// Borrows the selected original primary occurrence; the caller retains it until this owner retires.
    /// Only the exact physical sibling VRAM package is opened here. Expanded sources use their own package table.
    /// </summary>
    internal static P8Ps3ParkSource? TryOpen(AssetSource main, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(main);
        token.ThrowIfCancellationRequested();
        if (main is FileSystemAssetSource file)
        {
            try
            {
                return TryOpen(file.FileSystemPath, token);
            }
            catch (InvalidDataException failure) when (failure.Data.Contains(OtherMainMarker) &&
                ArchiveFileSystem.IsUnmarkedInputFailure(failure))
            {
                // Normal Models browsing also visits props beside the park's main.
                // Open already retired its own packages before this non-match.
                return null;
            }
        }
        if (main is not ArchiveAssetSource archive || archive.Backend.Type != ArchiveAssetType.Pak ||
            archive.Backend.FileSystem.Parent is not null ||
            !Path.GetFileName(archive.Backend.ArchivePath).Equals(PrimaryName, StringComparison.OrdinalIgnoreCase) ||
            !ReferenceEquals(FindMain(archive.Backend.Entries, token), archive.Entry))
        {
            return null;
        }
        return Open(archive.Backend.ArchivePath, archive, null, token);
    }

    /// <summary>Registers the exact primary and sibling VRAM packages with their shared folder scan lifetime.</summary>
    internal static P8Ps3ParkSource? ReadFolderPackage(string package, ExploreSourceLifetime folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Path.GetFileName(package).Equals(PrimaryName, StringComparison.OrdinalIgnoreCase) &&
            FindPrimaryPackage(package) is { } physical ? Open(physical, null, null, token, folder) : null;
    }

    private static P8Ps3ParkSource? Open(string package, ArchiveAssetSource? borrowed,
        FileSystemAssetSource? selected, CancellationToken token, ExploreSourceLifetime? folder = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(package))!;
        if (FileSystemAssetSource.FindRelativeFile(directory, VramName) is not { } vramPath)
        {
            return null;
        }
        var owners = new List<IAsyncDisposable>(6);
        try
        {
            var primary = borrowed?.Backend ?? OpenPackage(package, owners, token, folder);
            var mainEntry = FindMain(primary.Entries, token)
                ?? throw new InvalidDataException("Skate Park has no unique original main scene.");
            AssetSource main = borrowed ?? new ArchiveAssetSource(primary, mainEntry);
            if (selected is not null)
            {
                var expected = ExpandedPath(primary, mainEntry);
                if (expected is null || !SamePath(expected, selected.FileSystemPath))
                {
                    var failure = new InvalidDataException("The selected file is not this package's original main scene occurrence.");
                    failure.Data[OtherMainMarker] = true;
                    throw failure;
                }
                if (new FileInfo(expected).Length != mainEntry.Size)
                {
                    throw new InvalidDataException("The selected main scene has a different extent from its original package entry.");
                }
                RetainExpandedFile(selected, owners, token);
                main = selected;
            }
            var textureEntry = FindResource(primary.Entries, TextureType, mainEntry.PakParentChecksum, null, token)
                ?? throw new InvalidDataException("Skate Park's main texture dictionary is missing or ambiguous.");
            if (textureEntry.PakParentChecksum != 0)
            {
                throw new InvalidDataException("Skate Park's texture dictionary has an unexpected owner.");
            }
            var vram = OpenPackage(vramPath, owners, token, folder);
            var geometryEntry = FindResource(vram.Entries, GeometryVramType, null, mainEntry.PakFullNameChecksum, token)
                ?? throw new InvalidDataException("Skate Park's original geometry VRAM is missing or ambiguous.");
            var textureVramEntry = FindResource(vram.Entries, TextureVramType, null, textureEntry.PakFullNameChecksum, token)
                ?? throw new InvalidDataException("Skate Park's original texture VRAM is missing or ambiguous.");

            var geometry = Source(vram, geometryEntry, selected is not null, owners, token);
            var textures = Source(primary, textureEntry, selected is not null, owners, token);
            var textureVram = Source(vram, textureVramEntry, selected is not null, owners, token);
            token.ThrowIfCancellationRequested();
            return new P8Ps3ParkSource(main, geometry, textures, textureVram, owners.ToArray());
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, owners.ToArray(), nameof(P8Ps3ParkSource));
            throw;
        }
    }

    private static ArchiveAssetBackend OpenPackage(string path, List<IAsyncDisposable> owners, CancellationToken token,
        ExploreSourceLifetime? folder)
    {
        token.ThrowIfCancellationRequested();
        if (folder is not null)
        {
            return folder.OpenFolderArchive(path, token, ".ps3", ArchiveAssetType.Pak)
                ?? throw new InvalidDataException($"Cannot open Project 8 PS3 package '{path}'.");
        }
        var backend = ArchiveAssetBackend.TryOpen(path)
            ?? throw new InvalidDataException($"Cannot open Project 8 PS3 package '{path}'.");
        owners.Add(new ExploreArchiveOwner(backend.FileSystem));
        if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.Parent is not null)
        {
            throw new InvalidDataException($"Not an original PS3 PAK: '{path}'.");
        }
        token.ThrowIfCancellationRequested();
        return backend;
    }

    private static ArchiveEntry? FindMain(IReadOnlyList<ArchiveEntry> entries, CancellationToken token)
        => FindResource(entries, SceneType, null, null, token);

    private static ArchiveEntry? FindResource(IReadOnlyList<ArchiveEntry> entries, uint type, uint? key,
        uint? parent, CancellationToken token)
    {
        ArchiveEntry? found = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.PakTypeHash != type || entry.PakAssetChecksum != ZoneKey ||
                key.HasValue && entry.PakFullNameChecksum != key.Value ||
                parent.HasValue && entry.PakParentChecksum != parent.Value)
            {
                continue;
            }
            if ((entry.PakFlags & ~0x20u) != 0)
            {
                if (key.HasValue || parent.HasValue)
                {
                    return null;
                }
                continue;
            }
            if (found is not null || entry.PakFullNameChecksum == 0 || entry.InCompanion ||
                entry.Size is <= 0 or > int.MaxValue)
            {
                return null;
            }
            found = entry;
        }
        return found;
    }

    private static AssetSource Source(ArchiveAssetBackend backend, ArchiveEntry entry, bool expanded,
        List<IAsyncDisposable> owners, CancellationToken token)
    {
        if (expanded && ExpandedPath(backend, entry) is { } path)
        {
            if (new FileInfo(path).Length != entry.Size)
            {
                throw new InvalidDataException($"Expanded original companion has a different extent: '{path}'.");
            }
            var file = new FileSystemAssetSource(path);
            RetainExpandedFile(file, owners, token);
            return file;
        }
        return new ArchiveAssetSource(backend, entry);
    }

    private static string? ExpandedPath(ArchiveAssetBackend backend, ArchiveEntry entry)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(backend.ArchivePath))!;
        return FileSystemAssetSource.FindRelativeFile(directory,
            Path.GetFileNameWithoutExtension(backend.ArchivePath) + "/" + entry.FullName);
    }

    private static void RetainExpandedFile(FileSystemAssetSource file, List<IAsyncDisposable> owners,
        CancellationToken token)
    {
        var stream = file.OpenRead(token);
        try
        {
            // Stream already implements IAsyncDisposable. Retire expanded handles before their packages.
            owners.Insert(0, stream);
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [stream], "P8Ps3ParkSource.ExpandedFile");
            throw;
        }
    }

    private static bool SamePath(string left, string right) =>
        Path.GetFullPath(left).Equals(Path.GetFullPath(right), OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public void Dispose() => AssetInputRetirement.RetireOwner(_owner);
}
