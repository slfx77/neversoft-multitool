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
        new("PB Natas", "crib_objects", ModelType, 0xF30E2F0F, 0, ModelVramType, TextureVramType, ".mdl.ps3")
        {
            Prop = new(0x5EDE99A7, 0xE33852CC, 0x0E6CD675, 0x82D7135E)
        }
    ];

    private readonly Ps3ParkPackage _resources;

    private ProvingGroundPs3PropSource(string name, Ps3ParkPackage resources)
    {
        Name = name;
        _resources = resources;
    }

    internal string Name { get; }

    internal static bool IsPackage(string path) => Props.Any(profile =>
        Path.GetFileName(path).Equals(profile.PrimaryName, StringComparison.OrdinalIgnoreCase));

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
        return ProvingGroundPs3GlobalTextures.WithGlobals(_resources.Main, scene, local, park: true, token) ?? local;
    }

    public void Dispose() => _resources.Dispose();
}
