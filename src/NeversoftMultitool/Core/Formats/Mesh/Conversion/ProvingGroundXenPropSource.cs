// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NativeScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Resolves an Xbox 360 Warehouse prop from its original model and texture records.</summary>
internal sealed record ProvingGroundXenPropSource(ArchiveAssetSource TextureBank, string MaterialLibrary)
{
    internal const string Name = "PB Natas";
    private const string Package = "crib_objects.pak.xen";
    private const uint ModelType = 0x9BCC234D;
    private const uint ModelKey = 0xF30E2F0F;
    private const uint TextureType = 0x8BFA5E8E;
    private const uint TextureKey = 0xE33852CC;
    private const uint AssetName = 0x5EDE99A7;

    internal static bool IsPackage(string path) =>
        Path.GetFileName(path).Equals(Package, StringComparison.OrdinalIgnoreCase);

    internal static bool IsInstallPackage(string path) =>
        IsPackage(path) && FindMaterialLibrary(path) is not null;

    internal static ArchiveAssetSource? FindModel(ArchiveAssetBackend backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (backend.Type != ArchiveAssetType.Pak || backend.FileSystem.Parent is not null ||
            !IsPackage(backend.ArchivePath) ||
            ProvingGroundXenParkSource.FindEntry(backend.Entries, ModelKey, ModelType) is not { } model)
        {
            return null;
        }

        var source = new ArchiveAssetSource(backend, model);
        return Resolve(source, token) is not null ? source : null;
    }

    internal static ProvingGroundXenPropSource? Resolve(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is not ArchiveAssetSource { Backend: { Type: ArchiveAssetType.Pak } backend } archive ||
            backend.FileSystem.Parent is not null || !IsPackage(backend.ArchivePath) ||
            archive.Entry is not { PakTypeHash: ModelType, PakFullNameChecksum: ModelKey, PakNameChecksum: AssetName,
                PakParentChecksum: TextureKey, PakAssetChecksum: 0, PakFlags: 0, Size: > 0, InCompanion: false } ||
            !ReferenceEquals(ProvingGroundXenParkSource.FindEntry(backend.Entries, ModelKey, ModelType), archive.Entry) ||
            ProvingGroundXenParkSource.FindEntry(backend.Entries, TextureKey, TextureType)
                is not { PakNameChecksum: AssetName, PakParentChecksum: 0, PakAssetChecksum: 0, PakFlags: 0 } texture ||
            FindMaterialLibrary(backend.ArchivePath) is not { } library)
        {
            return null;
        }

        return new ProvingGroundXenPropSource(new ArchiveAssetSource(backend, texture), library);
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
                    NextGenXen: { DiffuseTextureIndex: 0, ProvingGroundAlphaReference: 0 },
                    ProvingGroundDiffuseUv: 0,
                    ProvingGroundDiffuseTiling: 1f,
                    Passes: [{ TextureChecksum: > 0 } diffuse]
                })
            {
                throw new InvalidDataException("An Xbox 360 PB Natas draw lacks its original base texture binding.");
            }
            required.Add(diffuse.TextureChecksum);
        }
        if (required.Count == 0)
        {
            throw new InvalidDataException("The Xbox 360 PB Natas model has no textured draws.");
        }
        if (!decodeTextures)
        {
            return (scene, null);
        }

        var decoded = NextGenTexFile.ReadXenonSelection(TextureBank.ReadBytes(), required, token);
        if (!required.SetEquals(decoded.Select(static texture => texture.Checksum)))
        {
            throw new InvalidDataException("The original Xbox 360 PB Natas texture dictionary is incomplete.");
        }
        var textures = NextGenSkinTextures.FromDecoded(new Ps2TexResult(decoded))
                       ?? throw new InvalidDataException("The Xbox 360 PB Natas base textures could not be decoded.");
        return (scene, textures);
    }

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
