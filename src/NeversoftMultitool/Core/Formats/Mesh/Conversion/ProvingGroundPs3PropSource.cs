// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves an individual retail PS3 prop selected in its original primary PAK.</summary>
internal sealed class ProvingGroundPs3PropSource : IDisposable
{
    private const uint ModelVramType = 0x66AEDA37;
    private const uint TextureVramType = 0xEA151F1C;

    private static readonly Ps3ParkPackage.Profile[] Props = ProvingGroundWarehouseProp.All.Select(static prop =>
        new Ps3ParkPackage.Profile(prop.Name, prop.PackageStem, ProvingGroundWarehouseProp.ModelType, prop.ModelKey,
            prop.TextureParentKey, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(prop.NameKey, prop.TextureKey, prop.Vram.GeometryKey, prop.Vram.TextureKey, prop.Vram.EmptyLocalTextures)
        }).ToArray();

    private readonly Ps3ParkPackage _resources;

    private ProvingGroundPs3PropSource(string name, Ps3ParkPackage resources)
    {
        Name = name;
        _resources = resources;
    }

    internal string Name { get; }

    internal static bool IsPackage(string path) => ExpectedModelCount(path) > 0;

    internal static int ExpectedModelCount(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".pak.ps3", StringComparison.OrdinalIgnoreCase)
            ? Props.Count(profile => name.Equals(profile.PrimaryName, StringComparison.OrdinalIgnoreCase))
            : 0;
    }

    internal static IEnumerable<ArchiveAssetSource> FindModels(ArchiveAssetBackend backend, CancellationToken token)
    {
        foreach (var entry in backend.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (GetProfile(backend, entry) is not null)
            {
                yield return new ArchiveAssetSource(backend, entry);
            }
        }
    }

    internal static ProvingGroundPs3PropSource? TryOpen(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource archive && GetProfile(archive.Backend, archive.Entry) is { } profile &&
            Ps3ParkPackage.TryOpen(profile, archive, token) is { } resources)
        {
            return new ProvingGroundPs3PropSource(profile.Name, resources);
        }
        return null;
    }

    private static Ps3ParkPackage.Profile? GetProfile(ArchiveAssetBackend backend, ArchiveEntry entry)
    {
        if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.Parent is not null ||
            entry.PakTypeHash != ProvingGroundWarehouseProp.ModelType || entry.PakAssetChecksum != 0 || entry.PakFlags != 0)
        {
            return null;
        }
        var package = Path.GetFileName(backend.ArchivePath);
        return Array.Find(Props, profile => profile.MainKey == entry.PakFullNameChecksum &&
            profile.Prop is { } prop && prop.ModelNameKey == entry.PakNameChecksum &&
            prop.TextureKey == entry.PakParentChecksum &&
            package.Equals(profile.PrimaryName, StringComparison.OrdinalIgnoreCase));
    }

    internal XbxScene.XbxScene Parse(byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Project8Ps3ParkSceneFile.ParseProvingGround(data, _resources.GeometryVram.ReadBytes(), token);
    }

    internal MeshChecksumTextureResolver LoadTextures(XbxScene.XbxScene scene, CancellationToken token)
    {
        var local = NextGenSkinTextures.ReadPark(_resources.Textures, _resources.TextureVram, token).Diffuse;
        var textures = ProvingGroundPs3GlobalTextures.WithGlobals(_resources.Main, scene, local, park: true, token) ?? local;
        var drawnMaterials = new HashSet<uint>();
        foreach (var sector in scene.Sectors)
        {
            token.ThrowIfCancellationRequested();
            foreach (var mesh in sector.Meshes)
            {
                drawnMaterials.Add(mesh.MaterialChecksum);
            }
        }
        foreach (var material in scene.Materials)
        {
            token.ThrowIfCancellationRequested();
            if (drawnMaterials.Contains(material.Checksum) && material.NextGenPs3?.DiffuseTextureIndex is not null &&
                material.Passes is [{ TextureChecksum: > 0 } pass] && textures(pass.TextureChecksum) is not { Length: > 0 })
            {
                throw new InvalidDataException($"The original PS3 diffuse texture {pass.TextureChecksum:X8} for {Name} is missing.");
            }
        }
        return textures;
    }

    public void Dispose() => _resources.Dispose();
}
