// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains an original PS3 scene or model and its paired geometry and texture resources.</summary>
internal sealed class Ps3ParkPackage : IDisposable
{
    internal sealed record PropIdentity(uint ModelNameKey, uint TextureKey, uint GeometryVramKey, uint TextureVramKey,
        bool EmptyLocalTextures = false);

    internal sealed record ParkResourceIdentity(uint TextureKey, uint GeometryVramKey, uint TextureVramKey);

    internal sealed record Profile(string Name, string Zone, uint SceneType, uint? MainKey,
        uint TextureParent, uint GeometryVramType, uint TextureVramType, string SceneExtension)
    {
        internal string PrimaryName { get; } = Zone + ".pak.ps3";
        internal uint ZoneKey { get; } = QbChecksum.HashLower(Zone);
        internal PropIdentity? Prop { get; init; }
        internal ParkResourceIdentity? ParkResources { get; init; }
    }

    private const string OtherMainMarker = "Ps3ParkPackage.OtherMain";
    private const uint TextureType = 0x8BFA5E8E;
    private readonly MediaInputOwner _owner;

    private Ps3ParkPackage(AssetSource main, ArchiveAssetSource originalMain, AssetSource geometryVram, AssetSource textures,
        AssetSource? textureVram, IAsyncDisposable[] owners)
    {
        Main = main;
        OriginalMain = originalMain;
        GeometryVram = geometryVram;
        Textures = textures;
        TextureVram = textureVram;
        _owner = new MediaInputOwner(owners);
    }

    internal AssetSource Main { get; }
    internal ArchiveAssetSource OriginalMain { get; }
    internal AssetSource GeometryVram { get; }
    internal AssetSource Textures { get; }
    internal AssetSource? TextureVram { get; }

    /// <summary>Locates the exact primary package without parsing it or searching unrelated installations.</summary>
    internal static string? FindPrimaryPackage(Profile profile, string input)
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
                if (FileSystemAssetSource.FindRelativeFile(path, prefix + profile.PrimaryName) is { } package)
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
        if (Path.GetFileName(path).Equals(profile.PrimaryName, StringComparison.OrdinalIgnoreCase))
        {
            return FileSystemAssetSource.FindRelativeFile(parent, profile.PrimaryName);
        }
        if (!path.EndsWith(profile.SceneExtension, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        for (var directory = new DirectoryInfo(parent); directory is not null; directory = directory.Parent)
        {
            if (directory.Name.Equals(profile.Zone + ".pak", StringComparison.OrdinalIgnoreCase))
            {
                return directory.Parent is { } owner
                    ? FileSystemAssetSource.FindRelativeFile(owner.FullName, profile.PrimaryName) : null;
            }
        }
        return null;
    }

    /// <summary>Checks the original primary entry table without opening its VRAM sibling or scene payload.</summary>
    internal static bool HasOwnedPrimary(Profile profile, string package, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var backend = ArchiveAssetBackend.TryOpen(package);
        if (backend is null)
        {
            return false;
        }

        var input = new ExploreArchiveOwner(backend.FileSystem);
        bool matches;
        try
        {
            matches = backend.Type == ArchiveAssetType.Pak && backend.FileSystem.Parent is null &&
                FindMain(profile, backend.Entries, token) is { } main &&
                FindResource(profile, backend.Entries, TextureType, main.PakParentChecksum, null, token) is { } textures &&
                HasTextureOwner(profile, textures);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [input], nameof(Ps3ParkPackage));
            throw;
        }

#pragma warning disable CA2000 // RetireOwner disposes this owner or the catch retains it for retry on the failure.
        var owner = new MediaInputOwner(input);
#pragma warning restore CA2000
        try
        {
            AssetInputRetirement.RetireOwner(owner);
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            throw;
        }
        return matches;
    }

    /// <summary>Owns both physical packages; expanded inputs remain selected and retain read handles.</summary>
    internal static Ps3ParkPackage? TryOpen(Profile profile, string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (FindPrimaryPackage(profile, input) is not { } package)
        {
            return null;
        }
        var selected = !Directory.Exists(input) && !SamePath(input, package)
            ? new FileSystemAssetSource(Path.GetFullPath(input)) : null;
        return Open(profile, package, null, selected, token);
    }

    /// <summary>
    /// Borrows the selected original primary occurrence; the caller retains it until this owner retires.
    /// Only the exact physical sibling VRAM package is opened here. Expanded sources use their own package table.
    /// </summary>
    internal static Ps3ParkPackage? TryOpen(Profile profile, AssetSource main, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(main);
        token.ThrowIfCancellationRequested();
        if (main is FileSystemAssetSource file)
        {
            try
            {
                return TryOpen(profile, file.FileSystemPath, token);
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
            !Path.GetFileName(archive.Backend.ArchivePath).Equals(profile.PrimaryName, StringComparison.OrdinalIgnoreCase) ||
            !ReferenceEquals(FindMain(profile, archive.Backend.Entries, token), archive.Entry))
        {
            return null;
        }
        return Open(profile, archive.Backend.ArchivePath, archive, null, token);
    }

    /// <summary>Registers the exact primary and sibling VRAM packages with their shared folder scan lifetime.</summary>
    internal static Ps3ParkPackage? ReadFolderPackage(Profile profile, string package, ExploreSourceLifetime folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Path.GetFileName(package).Equals(profile.PrimaryName, StringComparison.OrdinalIgnoreCase) &&
            FindPrimaryPackage(profile, package) is { } physical ? Open(profile, physical, null, null, token, folder) : null;
    }

    private static Ps3ParkPackage? Open(Profile profile, string package, ArchiveAssetSource? borrowed,
        FileSystemAssetSource? selected, CancellationToken token, ExploreSourceLifetime? folder = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(package))!;
        if (FileSystemAssetSource.FindRelativeFile(directory, profile.Zone + "_vram.pak.ps3") is not { } vramPath)
        {
            return null;
        }
        var owners = new List<IAsyncDisposable>(6);
        try
        {
            var primary = borrowed?.Backend ?? OpenPackage(package, owners, token, folder);
            var mainEntry = FindMain(profile, primary.Entries, token)
                ?? throw new InvalidDataException("The PS3 park has no unique original main scene.");
            var originalMain = borrowed ?? new ArchiveAssetSource(primary, mainEntry);
            AssetSource main = originalMain;
            if (selected is not null)
            {
                var expected = ExpandedPath(primary, mainEntry);
                if (profile.MainKey.HasValue && (expected is null || !SamePath(expected, selected.FileSystemPath)))
                {
                    expected = FindExpandedScene(profile, primary, mainEntry, selected, token);
                }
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
            var textureEntry = FindResource(profile, primary.Entries, TextureType, mainEntry.PakParentChecksum, null, token)
                ?? throw new InvalidDataException("The PS3 park's main texture dictionary is missing or ambiguous.");
            if (!HasTextureOwner(profile, textureEntry))
            {
                throw new InvalidDataException("The PS3 park texture dictionary has an unexpected owner.");
            }
            var vram = OpenPackage(vramPath, owners, token, folder);
            var geometryEntry = FindResource(profile, vram.Entries, profile.GeometryVramType,
                profile.ParkResources?.GeometryVramKey ?? profile.Prop?.GeometryVramKey, mainEntry.PakFullNameChecksum, token)
                ?? throw new InvalidDataException("The PS3 park's original geometry VRAM is missing or ambiguous.");
            var textureVramEntry = FindResource(profile, vram.Entries, profile.TextureVramType,
                profile.ParkResources?.TextureVramKey ?? profile.Prop?.TextureVramKey, textureEntry.PakFullNameChecksum, token);
            if (profile.Prop is { EmptyLocalTextures: true } empty)
            {
                // The original empty TVX entries have zero size and are omitted by the archive listing.
                if (primary.Entries.Any(entry => entry.PakFullNameChecksum == empty.TextureVramKey) ||
                    vram.Entries.Any(entry => entry.PakFullNameChecksum == empty.TextureVramKey))
                {
                    throw new InvalidDataException("A PS3 prop with an empty local texture bank unexpectedly declares texture pixels.");
                }
            }
            else if (textureVramEntry is null)
            {
                throw new InvalidDataException("The PS3 scene's original texture VRAM is missing or ambiguous.");
            }
            if (profile.Prop is not null)
            {
                // Prop TOCs also declare both VRAM extents in the primary PAK. Only the sibling owns the payloads.
                CheckVramDeclaration(profile, primary.Entries, geometryEntry, token);
                if (textureVramEntry is not null)
                {
                    CheckVramDeclaration(profile, primary.Entries, textureVramEntry, token);
                }
            }

            var geometry = Source(vram, geometryEntry, selected is not null, owners, token);
            var textures = Source(primary, textureEntry, selected is not null, owners, token);
            var textureVram = textureVramEntry is null ? null : Source(vram, textureVramEntry, selected is not null, owners, token);
            token.ThrowIfCancellationRequested();
            return new Ps3ParkPackage(main, originalMain, geometry, textures, textureVram, owners.ToArray());
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, owners.ToArray(), nameof(Ps3ParkPackage));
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
                ?? throw new InvalidDataException($"Cannot open PS3 package '{path}'.");
        }
        var backend = ArchiveAssetBackend.TryOpen(path)
            ?? throw new InvalidDataException($"Cannot open PS3 package '{path}'.");
        owners.Add(new ExploreArchiveOwner(backend.FileSystem));
        if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.Parent is not null)
        {
            throw new InvalidDataException($"Not an original PS3 PAK: '{path}'.");
        }
        token.ThrowIfCancellationRequested();
        return backend;
    }

    private static ArchiveEntry? FindMain(Profile profile, IReadOnlyList<ArchiveEntry> entries, CancellationToken token)
        => FindResource(profile, entries, profile.SceneType, profile.MainKey, profile.Prop?.TextureKey, token);

    private static bool HasTextureOwner(Profile profile, ArchiveEntry texture) =>
        texture.PakParentChecksum == profile.TextureParent &&
        (profile.ParkResources is not { } expected || texture.PakFullNameChecksum == expected.TextureKey);

    private static void CheckVramDeclaration(Profile profile, IReadOnlyList<ArchiveEntry> primary,
        ArchiveEntry payload, CancellationToken token)
    {
        var declaration = FindResource(profile, primary, payload.PakTypeHash, payload.PakFullNameChecksum,
            payload.PakParentChecksum, token);
        if (declaration?.Size != payload.Size)
        {
            throw new InvalidDataException($"The PS3 prop's primary PAK does not declare its sibling VRAM resource {payload.PakFullNameChecksum:X8} at the same size.");
        }
    }

    private static ArchiveEntry? FindResource(Profile profile, IReadOnlyList<ArchiveEntry> entries, uint type, uint? key,
        uint? parent, CancellationToken token)
    {
        ArchiveEntry? found = null;
        var assetKey = profile.Prop is null ? profile.ZoneKey : 0u;
        var allowedFlags = profile.Prop is null ? 0x20u : 0u;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.PakTypeHash != type || entry.PakAssetChecksum != assetKey ||
                profile.Prop is { } prop && entry.PakNameChecksum != prop.ModelNameKey ||
                key.HasValue && entry.PakFullNameChecksum != key.Value ||
                parent.HasValue && entry.PakParentChecksum != parent.Value)
            {
                continue;
            }
            if ((entry.PakFlags & ~allowedFlags) != 0)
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

    private static string? FindExpandedScene(Profile profile, ArchiveAssetBackend primary, ArchiveEntry entry,
        FileSystemAssetSource selected, CancellationToken token)
    {
        // Some disc expansions only retained the original short checksum, dropping occurrence suffixes.
        // Require this specific package directory, original basename, and identical source bytes.
        var parent = Path.GetDirectoryName(Path.GetFullPath(primary.ArchivePath))!;
        var dir = Path.Combine(parent, profile.Zone + ".pak");
        if (!SamePath(Path.GetDirectoryName(selected.FileSystemPath)!, dir))
        {
            return null;
        }
        var name = Path.GetFileName(selected.FileSystemPath);
        if (!(name.Equals(profile.Zone + profile.SceneExtension, StringComparison.OrdinalIgnoreCase) ||
            name.Equals($"{entry.PakNameChecksum:X8}{profile.SceneExtension}", StringComparison.OrdinalIgnoreCase)) ||
            new FileInfo(selected.FileSystemPath).Length != entry.Size)
        {
            return null;
        }
        token.ThrowIfCancellationRequested();
        return selected.ReadBytes().AsSpan().SequenceEqual(new ArchiveAssetSource(primary, entry).ReadBytes())
            ? selected.FileSystemPath : null;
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
            AssetInputRetirement.RetireFailedAdmission(failure, [stream], "Ps3ParkPackage.ExpandedFile");
            throw;
        }
    }

    private static bool SamePath(string left, string right) =>
        Path.GetFullPath(left).Equals(Path.GetFullPath(right), OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public void Dispose() => AssetInputRetirement.RetireOwner(_owner);
}
