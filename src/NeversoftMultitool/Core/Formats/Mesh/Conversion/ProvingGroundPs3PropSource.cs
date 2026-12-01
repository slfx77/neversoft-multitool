// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves an individual retail PS3 prop selected in its original primary PAK.</summary>
internal sealed class ProvingGroundPs3PropSource : IDisposable
{
    private const uint ModelType = 0x9BCC234D;
    private const uint ModelVramType = 0x66AEDA37;
    private const uint TextureVramType = 0xEA151F1C;

    private static readonly Ps3ParkPackage.Profile[] Props =
    [
        new("Small Kicker", "rigger_pieces", ModelType, 0xE4F0D254, 0xE01D52F1, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0x485761B1, 0xF4C6AF97, 0x19922B2E, 0x9529EE05)
        },
        new("Bridge Barrier", "crib_objects", ModelType, 0x4F126612, 0, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0x67D31144, 0x5F241BD1, 0xB2709F68, 0x3ECB5A43)
        },
        new("Water Wood", "crib_objects", ModelType, 0xEB363566, 0, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0x62D14043, 0xFB0048A5, 0x1654CC1C, 0x9AEF0937)
        },
        new("Girder", "crib_objects", ModelType, 0xF98D6482, 0, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0xB1DB4C2F, 0xE9BB1941, 0x04EF9DF8, 0x885458D3)
        },
        new("QP Barrier", "crib_objects", ModelType, 0xA79FC35F, 0, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0xDA6EE3A9, 0xB7A9BE9C, 0x5AFD3A25, 0xD646FF0E)
        },
        new("PB Natas", "crib_objects", ModelType, 0xF30E2F0F, 0, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0x5EDE99A7, 0xE33852CC, 0x0E6CD675, 0x82D7135E)
        },
        new("Slums Dumpster", "crib_objects", ModelType, 0x2B960695, 0, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0x5C411F66, 0x3BA07B56, 0xD6F4FFEF, 0x5A4F3AC4)
        },
        new("Camera Stand", "rigger_pieces", ModelType, 0xD5E27019, 0xE01D52F1, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0x0B65F9BB, 0xC5D40DDA, 0x28808963, 0xA43B4C48, EmptyLocalTextures: true)
        }
    ];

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
            entry.PakTypeHash != ModelType || entry.PakAssetChecksum != 0 || entry.PakFlags != 0)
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
