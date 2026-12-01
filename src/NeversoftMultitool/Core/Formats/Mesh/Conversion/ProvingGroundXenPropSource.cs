// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NativeScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves an Xbox 360 Warehouse prop from its original model and texture records.</summary>
internal sealed record ProvingGroundXenPropSource(string Name, ArchiveAssetSource TextureBank,
    string MaterialLibrary, string? EnvironmentPackage)
{
    private const string PackageSuffix = ".pak.xen";

    internal static bool IsPackage(string path)
    {
        var name = Path.GetFileName(path);
        if (!name.EndsWith(PackageSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var stem = name[..^PackageSuffix.Length];
        return ProvingGroundWarehouseProp.All.Any(prop => stem.Equals(prop.PackageStem, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsInstallPackage(string path) =>
        IsPackage(path) && FindMaterialLibrary(path) is not null;

    internal static IEnumerable<ArchiveAssetSource> FindModels(ArchiveAssetBackend backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.Parent is not null)
        {
            yield break;
        }
        foreach (var prop in ProvingGroundWarehouseProp.All)
        {
            token.ThrowIfCancellationRequested();
            if (IsPropPackage(backend.ArchivePath, prop) &&
                ProvingGroundXenParkSource.FindEntry(backend.Entries, prop.ModelKey, ProvingGroundWarehouseProp.ModelType) is { } model)
            {
                var source = new ArchiveAssetSource(backend, model);
                if (Resolve(source, token) is not null)
                {
                    yield return source;
                }
            }
        }
    }

    internal static ProvingGroundXenPropSource? Resolve(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is not ArchiveAssetSource { Backend: { Type: ArchiveAssetType.Pak } backend } archive ||
            backend.FileSystem.Parent is not null ||
            archive.Entry is not { PakTypeHash: ProvingGroundWarehouseProp.ModelType,
                PakAssetChecksum: 0, PakFlags: 0, Size: > 0, InCompanion: false })
        {
            return null;
        }
        var prop = ProvingGroundWarehouseProp.All.FirstOrDefault(candidate =>
            candidate.ModelKey == archive.Entry.PakFullNameChecksum && candidate.NameKey == archive.Entry.PakNameChecksum &&
            candidate.TextureKey == archive.Entry.PakParentChecksum && IsPropPackage(backend.ArchivePath, candidate));
        if (prop is null || !ReferenceEquals(ProvingGroundXenParkSource.FindEntry(backend.Entries, prop.ModelKey,
                ProvingGroundWarehouseProp.ModelType), archive.Entry) ||
            ProvingGroundXenParkSource.FindEntry(backend.Entries, prop.TextureKey, ProvingGroundWarehouseProp.TextureType)
                is not { PakAssetChecksum: 0, PakFlags: 0 } texture ||
            texture.PakNameChecksum != prop.NameKey || texture.PakParentChecksum != prop.TextureParentKey ||
            FindMaterialLibrary(backend.ArchivePath) is not { } library)
        {
            return null;
        }
        var directory = Path.GetDirectoryName(backend.ArchivePath)!;
        var environment = FileSystemAssetSource.FindRelativeFile(directory, "global_env_tex.pak.xen");
        return new ProvingGroundXenPropSource(prop.Name, new ArchiveAssetSource(backend, texture), library, environment);
    }

    internal (NativeScene Scene, MeshChecksumTextureResolver? Textures) Read(
        byte[] data, bool decodeTextures, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var materials = ProvingGroundXenParkMaterials.Read(data, new FileSystemAssetSource(MaterialLibrary).ReadBytes(), token);
        var scene = ProvingGroundXenParkSceneFile.Parse(data, materials, token);
        var required = new HashSet<uint>();
        foreach (var mesh in scene.Sectors.SelectMany(static sector => sector.Meshes))
        {
            token.ThrowIfCancellationRequested();
            if (!materials.TryGetValue(mesh.MaterialChecksum, out var material) ||
                material is not
                {
                    NextGenXen.DiffuseTextureIndex: not null,
                    ProvingGroundDiffuseUv: not null,
                    Passes: [{ TextureChecksum: > 0 } diffuse]
                })
            {
                throw new InvalidDataException($"An Xbox 360 draw for {Name} lacks its original base texture binding.");
            }
            required.Add(diffuse.TextureChecksum);
        }
        if (required.Count == 0)
        {
            throw new InvalidDataException($"The Xbox 360 model for {Name} has no textured draws.");
        }
        if (!decodeTextures)
        {
            return (scene, null);
        }

        return (scene, ProvingGroundXenParkSource.LoadBaseTextures(Name, TextureBank, EnvironmentPackage, required, token));
    }

    private static bool IsPropPackage(string path, ProvingGroundWarehouseProp prop) =>
        Path.GetFileName(path).Equals(prop.PackageStem + PackageSuffix, StringComparison.OrdinalIgnoreCase);

    private static string? FindMaterialLibrary(string path)
    {
        var pak = new FileInfo(path).Directory;
        var compressed = pak?.Parent;
        var data = compressed?.Parent;
        if (pak?.Name.Equals("PAK", StringComparison.OrdinalIgnoreCase) != true ||
            compressed?.Name.Equals("COMPRESSED", StringComparison.OrdinalIgnoreCase) != true ||
            data?.Name.Equals("DATA", StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }
        return FileSystemAssetSource.FindRelativeFile(data.FullName, "FXFILES/MaterialLibrary.bin.xen");
    }
}
