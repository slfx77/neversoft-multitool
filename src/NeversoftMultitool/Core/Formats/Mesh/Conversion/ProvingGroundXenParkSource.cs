// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.Media;
using NativeScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Finds original Xbox 360 park scenes with their local and shared texture banks.</summary>
internal static class ProvingGroundXenParkSource
{
    internal const string Name = "Your Skate Lounge";
    internal const string Zone = "z_crib";
    internal const string BedroomZone = "z_bedroom";
    internal const string BellZone = "z_bell";
    private const uint BellSceneKey = 0xF0AD910F;
    private const uint BellTextureKey = 0x576C955D;
    private const uint BellZoneKey = 0xA408E639;
    private const uint BellAssetKey = 0x0CB8177A;
    private const uint ZoneHeaderType = 0x43904241;
    private const uint SceneType = 0x2C3B5ADC;
    private const uint TextureType = 0x8BFA5E8E;
    private const uint EnvironmentTextureKey = 0x695100C3;
    private const uint AdvertisingTextureKey = 0x5402F5E5;
    private static readonly string[] PackageDirectories = ["DATA/COMPRESSED/ZONES/", "COMPRESSED/ZONES/", "ZONES/", ""];
    private static readonly Profile[] Profiles =
    [
        new(Name, Zone, 0x3F19314A, 0x98D83518),
        new("Bedroom", BedroomZone, 0xAB0B6E29, 0x0CCA6A7B),
        new("Bell", BellZone, BellSceneKey, BellTextureKey)
    ];

    private sealed record Profile(string Name, string Zone, uint SceneKey, uint TextureKey)
    {
        internal string Package { get; } = Zone + ".pak.xen";
    }

    internal static bool IsPackage(string path) => FindProfile(path) is not null;

    internal static string? FindPackage(string input) => FindCandidates(input).FirstOrDefault().Path;

    private static Profile? FindProfile(string path)
    {
        var name = Path.GetFileName(path);
        return Profiles.FirstOrDefault(profile => profile.Package.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<(Profile Profile, string Path)> FindCandidates(string input)
    {
        if (File.Exists(input))
        {
            if (FindProfile(input) is { } profile && FindCompanions(input) is not null)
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
                if (FileSystemAssetSource.FindRelativeFile(input, directory + profile.Package) is { } original &&
                    FindCompanions(original) is not null)
                {
                    yield return (profile, original);
                }
            }
        }
    }

    internal static IReadOnlyList<XenParkListing> FindCatalog(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parks = new List<XenParkListing>();
        var seen = new HashSet<Profile>();
        foreach (var (profile, path) in FindCandidates(input))
        {
            token.ThrowIfCancellationRequested();
            if (seen.Contains(profile) || TryOpen(path, token) is not { } main)
            {
                continue;
            }
            using var owner = main.Backend.FileSystem;
            parks.Add(new XenParkListing(profile.Name, profile.Zone, path, main.EntryName));
            seen.Add(profile);
        }
        return parks;
    }

    internal static ArchiveAssetSource? TryOpen(string package, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindProfile(package) is null || FindCompanions(package) is null ||
            ArchiveAssetBackend.TryOpen(package) is not { } backend)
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
            AssetInputRetirement.RetireFailedAdmission(failure, [new ExploreArchiveOwner(backend.FileSystem)],
                nameof(ProvingGroundXenParkSource));
            throw;
        }
        backend.FileSystem.Dispose();
        return null;
    }

    internal static ArchiveAssetSource? FindMain(ArchiveAssetBackend backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.Parent is not null ||
            FindProfile(backend.ArchivePath) is not { } profile || FindCompanions(backend.ArchivePath) is null ||
            FindEntry(backend.Entries, profile.SceneKey, SceneType) is not { PakFlags: 0 } scene ||
            scene.PakParentChecksum != profile.TextureKey ||
            FindEntry(backend.Entries, profile.TextureKey, TextureType) is not { } textures ||
            profile.Zone == BellZone && (FindEntry(backend.Entries, BellZoneKey, ZoneHeaderType) is not
                { PakFlags: 0, PakAssetChecksum: BellAssetKey, PakNameChecksum: BellAssetKey, PakParentChecksum: 0 } ||
                textures is not { PakFlags: 0, PakAssetChecksum: BellAssetKey, PakNameChecksum: BellAssetKey, PakParentChecksum: BellZoneKey } ||
                scene is not { PakAssetChecksum: BellAssetKey, PakNameChecksum: BellAssetKey }))
        {
            return null;
        }
        return new ArchiveAssetSource(backend, scene);
    }

    internal static Resources? Resolve(AssetSource source, CancellationToken token)
    {
        if (source is not ArchiveAssetSource archive || FindProfile(archive.Backend.ArchivePath) is not { } profile ||
            !ReferenceEquals(FindMain(archive.Backend, token)?.Entry, archive.Entry) ||
            FindCompanions(archive.Backend.ArchivePath) is not { } files ||
            FindEntry(archive.Backend.Entries, profile.TextureKey, TextureType) is not { } local)
        {
            return null;
        }
        return new Resources(profile.Name, profile.Zone,
            new ArchiveAssetSource(archive.Backend, local), files.MaterialLibrary, files.EnvironmentPackage, files.AdvertisingPackage);
    }

    internal sealed record Resources(string Name, string Zone, ArchiveAssetSource ZoneTextures,
        string MaterialLibrary, string EnvironmentPackage, string? AdvertisingPackage)
    {
        internal MeshChecksumTextureResolver LoadTextures(NativeScene scene, CancellationToken token)
        {
            var usedMaterials = scene.Sectors.SelectMany(sector => sector.Meshes).Select(mesh => mesh.MaterialChecksum).ToHashSet();
            var required = scene.Materials.Where(material => usedMaterials.Contains(material.Checksum))
                .SelectMany(material => material.Passes).Select(pass => pass.TextureChecksum).Where(key => key != 0).ToHashSet();
            var billboard = Zone == BellZone
                ? scene.Materials.SingleOrDefault(material => material.Checksum == ProvingGroundBellBillboardDraw.Material)
                : null;
            return LoadBaseTextures(Name, ZoneTextures, EnvironmentPackage, required, token,
                Zone == BellZone ? ProvingGroundBellBillboardDraw.MaskTexture : null, AdvertisingPackage, billboard);
        }
    }

    internal static MeshChecksumTextureResolver LoadBaseTextures(string name, ArchiveAssetSource localBank,
        string? environmentPackage, HashSet<uint> required, CancellationToken token, uint? environmentOnlyTexture = null,
        string? advertisingPackage = null, XbxMaterial? bellBillboard = null)
    {
        if (environmentOnlyTexture is { } environmentKey)
        {
            required.Remove(environmentKey);
        }
        var textures = NextGenTexFile.ReadXenonSelection(localBank.ReadBytes(), required, token,
            retainLowerMips: bellBillboard is null ? null :
                (ProvingGroundBellBillboardDraw.DiffuseTexture, levels => bellBillboard.XenDiffuseLowerMips = levels));
        required.ExceptWith(textures.Select(static texture => texture.Checksum));
        if (environmentOnlyTexture is { } requiredEnvironment)
        {
            // Bell's ScreenAligned mask is authored in the environment dictionary.
            required.Add(requiredEnvironment);
        }
        if (required.Count != 0 && environmentPackage is not null)
        {
            var environmentTextures = NextGenTexFile.ReadXenonSelection(ReadGlobalBank(environmentPackage, EnvironmentTextureKey,
                environmentOnlyTexture.HasValue ? 0x123741F3u : null, token), required, token,
                retainLowerMips: bellBillboard is null ? null :
                    (ProvingGroundBellBillboardDraw.MaskTexture, levels => bellBillboard.XenMaskLowerMips = levels));
            textures.AddRange(environmentTextures);
            required.ExceptWith(environmentTextures.Select(static texture => texture.Checksum));
        }
        if (environmentOnlyTexture is { } expected && required.Contains(expected))
        {
            throw new InvalidDataException($"The original Xbox 360 environment bank lacks Bell mask {expected:X8}.");
        }
        if (required.Count != 0 && advertisingPackage is not null)
        {
            var advertisingTextures = NextGenTexFile.ReadXenonSelection(ReadGlobalBank(advertisingPackage, AdvertisingTextureKey,
                0x8874FFEA, token), required, token);
            textures.AddRange(advertisingTextures);
            required.ExceptWith(advertisingTextures.Select(static texture => texture.Checksum));
        }
        if (required.Count != 0)
        {
            throw new InvalidDataException($"The original Xbox 360 texture banks for {name} lack required texture {required.First():X8}.");
        }
        return NextGenSkinTextures.FromDecoded(new Ps2TexResult(textures))
            ?? throw new InvalidDataException($"The Xbox 360 diffuse texture bindings for {name} are incomplete.");
    }

    private static byte[] ReadGlobalBank(string path, uint key, uint? nameKey, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = ArchiveFileSystem.TryOpen(path)
            ?? throw new InvalidDataException("The original Xbox 360 global texture package could not be opened.");
        if (file.Type != ArchiveAssetType.Pak || FindEntry(file.Entries, key, TextureType) is not { } bank ||
            nameKey is { } expected && (bank.PakNameChecksum != expected ||
                bank is not { PakFlags: 0, PakAssetChecksum: 0, PakParentChecksum: 0 }))
        {
            throw new InvalidDataException("The Xbox 360 package lacks its original global texture dictionary.");
        }
        token.ThrowIfCancellationRequested();
        return file.ReadEntry(bank);
    }

    internal static ArchiveEntry? FindEntry(IEnumerable<ArchiveEntry> entries, uint key, uint type)
    {
        ArchiveEntry? found = null;
        foreach (var entry in entries)
        {
            if (entry.PakFullNameChecksum == key)
            {
                if (found is not null || entry.PakTypeHash != type || entry.InCompanion || entry.Size <= 0)
                {
                    return null;
                }
                found = entry;
            }
        }
        return found;
    }

    private static (string MaterialLibrary, string EnvironmentPackage, string? AdvertisingPackage)? FindCompanions(string package)
    {
        var zones = new FileInfo(package).Directory;
        var compressed = zones?.Parent;
        var data = compressed?.Parent;
        if (zones?.Name.Equals("ZONES", StringComparison.OrdinalIgnoreCase) != true ||
            compressed?.Name.Equals("COMPRESSED", StringComparison.OrdinalIgnoreCase) != true ||
            data?.Name.Equals("DATA", StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }
        var library = FileSystemAssetSource.FindRelativeFile(data.FullName, "FXFILES/MaterialLibrary.bin.xen");
        var environment = FileSystemAssetSource.FindRelativeFile(compressed.FullName, "PAK/global_env_tex.pak.xen");
        var bell = FindProfile(package)?.Zone == BellZone;
        var advertising = bell ? FileSystemAssetSource.FindRelativeFile(compressed.FullName, "PAK/global_ad_tex.pak.xen") : null;
        return library is not null && environment is not null && (!bell || advertising is not null)
            ? (library, environment, advertising) : null;
    }
}
