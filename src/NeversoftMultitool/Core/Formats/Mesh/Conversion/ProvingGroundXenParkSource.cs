// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.Media;
using NativeScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Identifies the original Xbox 360 lounge scene and its local and shared texture banks.</summary>
internal static class ProvingGroundXenParkSource
{
    internal const string Name = "Your Skate Lounge";
    internal const string Zone = "z_crib";
    private const string Package = Zone + ".pak.xen";
    private const uint SceneType = 0x2C3B5ADC;
    private const uint SceneKey = 0x3F19314A;
    private const uint TextureType = 0x8BFA5E8E;
    private const uint ZoneTextureKey = 0x98D83518;
    private const uint EnvironmentTextureKey = 0x695100C3;

    internal static bool IsPackage(string path) => Path.GetFileName(path).Equals(Package, StringComparison.OrdinalIgnoreCase);

    internal static string? FindPackage(string input)
    {
        var candidate = File.Exists(input) && IsPackage(input) ? Path.GetFullPath(input) : null;
        if (Directory.Exists(input))
        {
            candidate = FileSystemAssetSource.FindRelativeFile(input, "DATA/COMPRESSED/ZONES/" + Package)
                        ?? FileSystemAssetSource.FindRelativeFile(input, "COMPRESSED/ZONES/" + Package)
                        ?? FileSystemAssetSource.FindRelativeFile(input, "ZONES/" + Package)
                        ?? FileSystemAssetSource.FindRelativeFile(input, Package);
        }
        return candidate is not null && FindCompanions(candidate) is not null ? candidate : null;
    }

    internal static ArchiveAssetSource? TryOpen(string input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (FindPackage(input) is not { } package)
        {
            return null;
        }
        var backend = ArchiveAssetBackend.TryOpen(package)
            ?? throw new InvalidDataException("The Xbox 360 Skate Lounge package could not be opened.");
        try
        {
            return FindMain(backend, token)
                ?? throw new InvalidDataException("The package lacks the original Xbox 360 Skate Lounge scene and zone textures.");
        }
        catch (Exception failure)
        {
            AssetInputRetirement.RetireFailedAdmission(failure, [new ExploreArchiveOwner(backend.FileSystem)],
                nameof(ProvingGroundXenParkSource));
            throw;
        }
    }

    internal static ArchiveAssetSource? FindMain(ArchiveAssetBackend backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.Parent is not null ||
            !IsPackage(backend.ArchivePath) || FindCompanions(backend.ArchivePath) is null ||
            FindEntry(backend.Entries, SceneKey, SceneType) is not { PakFlags: 0, PakParentChecksum: ZoneTextureKey } scene ||
            FindEntry(backend.Entries, ZoneTextureKey, TextureType) is null)
        {
            return null;
        }
        return new ArchiveAssetSource(backend, scene);
    }

    internal static Resources? Resolve(AssetSource source, CancellationToken token)
    {
        if (source is not ArchiveAssetSource archive ||
            !ReferenceEquals(FindMain(archive.Backend, token)?.Entry, archive.Entry) ||
            FindCompanions(archive.Backend.ArchivePath) is not { } files ||
            FindEntry(archive.Backend.Entries, ZoneTextureKey, TextureType) is not { } local)
        {
            return null;
        }
        return new Resources(new ArchiveAssetSource(archive.Backend, local), files.MaterialLibrary, files.EnvironmentPackage);
    }

    internal sealed record Resources(ArchiveAssetSource ZoneTextures, string MaterialLibrary, string EnvironmentPackage)
    {
        internal MeshChecksumTextureResolver LoadTextures(NativeScene scene, CancellationToken token)
        {
            var usedMaterials = scene.Sectors.SelectMany(sector => sector.Meshes).Select(mesh => mesh.MaterialChecksum).ToHashSet();
            var required = scene.Materials.Where(material => usedMaterials.Contains(material.Checksum))
                .SelectMany(material => material.Passes).Select(pass => pass.TextureChecksum).Where(key => key != 0).ToHashSet();
            return LoadBaseTextures(Name, ZoneTextures, EnvironmentPackage, required, token);
        }
    }

    internal static MeshChecksumTextureResolver LoadBaseTextures(string name, ArchiveAssetSource localBank,
        string? environmentPackage, HashSet<uint> required, CancellationToken token)
    {
        var textures = NextGenTexFile.ReadXenonSelection(localBank.ReadBytes(), required, token);
        required.ExceptWith(textures.Select(static texture => texture.Checksum));
        if (required.Count != 0 && environmentPackage is not null)
        {
            var environmentTextures = NextGenTexFile.ReadXenonSelection(ReadEnvironmentBank(environmentPackage, token), required, token);
            textures.AddRange(environmentTextures);
            required.ExceptWith(environmentTextures.Select(static texture => texture.Checksum));
        }
        if (required.Count != 0)
        {
            throw new InvalidDataException($"The original Xbox 360 texture banks for {name} lack diffuse texture {required.First():X8}.");
        }
        return NextGenSkinTextures.FromDecoded(new Ps2TexResult(textures))
            ?? throw new InvalidDataException($"The Xbox 360 diffuse texture bindings for {name} are incomplete.");
    }

    private static byte[] ReadEnvironmentBank(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = ArchiveFileSystem.TryOpen(path)
            ?? throw new InvalidDataException("The original Xbox 360 environment texture package could not be opened.");
        if (file.Type != ArchiveAssetType.Pak || FindEntry(file.Entries, EnvironmentTextureKey, TextureType) is not { } bank)
        {
            throw new InvalidDataException("The Xbox 360 package lacks its original environment texture dictionary.");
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

    private static (string MaterialLibrary, string EnvironmentPackage)? FindCompanions(string package)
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
        return library is not null && environment is not null ? (library, environment) : null;
    }
}
