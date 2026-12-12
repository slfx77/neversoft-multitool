using System.Collections.Concurrent;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class NextGenSkinTextures
{
    internal static MeshChecksumTextureResolver? FromPs3Skin(AssetSource source, string skinFileName)
    {
        var name = MeshCompanionResolver.ArchiveEntryBasename(skinFileName);
        if (!name.Equals(MeshCompanionResolver.ArchiveEntryBasename(source.EntryName),
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        const string packaged = ".skin.skin.ps3";
        const string loose = ".skin.ps3";
        var inPackage = name.EndsWith(packaged, StringComparison.OrdinalIgnoreCase);
        var suffix = inPackage ? packaged : loose;
        if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || name.Length == suffix.Length)
        {
            return null;
        }

        var dictionaryName = name[..^suffix.Length] + (inPackage ? ".tex.stex.ps3" : ".tex.ps3");
        try
        {
            var dictionary = FindSibling(source, dictionaryName);
            if (dictionary is null)
            {
                return null;
            }

            var descriptor = dictionary.ReadBytes();
            if (!NextGenTexFile.TryProbe(descriptor, out var isPs3, out _) || !isPs3)
            {
                return null;
            }

            var pixels = NextGenVramTwinLocator.TryLoad(dictionary, descriptor, sameDirectoryOnly: true);
            return pixels is null ? null : FromDecoded(NextGenTexFile.Parse(descriptor, pixels));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or OverflowException)
        {
            // Geometry can still be opened when its optional texture files cannot be read.
            return null;
        }
    }

    internal static MeshChecksumTextureResolver? FromXenSkin(AssetSource source, string skinFileName)
    {
        var name = MeshCompanionResolver.ArchiveEntryBasename(skinFileName);
        if (!name.Equals(MeshCompanionResolver.ArchiveEntryBasename(source.EntryName), StringComparison.OrdinalIgnoreCase)
            || !MeshCompanionResolver.TryGetThawXenSkinTextureCompanionName(name, out var dictionaryName))
        {
            return null;
        }

        try
        {
            // Retail loose files use .tex.xen. A PAK can expose the same skater as
            // either name.skin.skin.xen/name.tex.stex.xen or name.skin.xen/name.stex.xen.
            var dictionary = FindSibling(source, dictionaryName);
            if (!name.EndsWith(".skin.skin.xen", StringComparison.OrdinalIgnoreCase))
            {
                var archiveDictionary = FindSibling(source, name[..^".skin.xen".Length] + ".stex.xen");
                if (archiveDictionary is not null && dictionary is not null)
                {
                    return null;
                }
                dictionary ??= archiveDictionary;
            }
            if (dictionary is null)
            {
                return null;
            }
            var bytes = dictionary.ReadBytes();
            return NextGenTexFile.TryProbe(bytes, out var isPs3, out _) && !isPs3
                ? FromDecoded(NextGenTexFile.Parse(bytes)) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException or OverflowException)
        {
            return null;
        }
    }

    private static AssetSource? FindSibling(AssetSource source, string name) => source switch
    {
        FileSystemAssetSource file when file.TryResolveCompanionPath(name) is { } path => new FileSystemAssetSource(path),
        ArchiveAssetSource archive => archive.OpenSameDirectoryCompanionSource(name),
        _ => null
    };

    internal static (MeshChecksumTextureResolver Diffuse, byte[] Dictionary, byte[] Vram) ReadParkWithWaterCubes(AssetSource textures, AssetSource? vram,
        IEnumerable<XbxMaterial> materials, Func<XbxMaterial, uint?> selectCube, CancellationToken token, bool bell = false)
    {
        var bank = ReadPark(textures, vram, token);
        var cubes = new Dictionary<uint, Ps3Bc1Cubemap?>();
        foreach (var material in materials)
        {
            token.ThrowIfCancellationRequested();
            if (bell && material.Checksum == ProvingGroundBellBillboardDraw.Material)
            {
                material.Ps3DiffuseSampling = (ProvingGroundPs3BellDiffuse.Sampler,
                    ProvingGroundPs3BellDiffuse.ReadLowerMips(bank.Dictionary, bank.Vram));
            }
            if (P8Ps3ParkUvs.IsUniformWhiteDiffuseCandidate(material))
            {
                material.P8Ps3DiffuseIsUniformWhite = NextGenTexFile.IsPs3WhiteBc1MipChain(
                    bank.Dictionary, bank.Vram, material.Passes[0].TextureChecksum);
            }
            if (selectCube(material) is not { } key)
            {
                continue;
            }
            if (!cubes.TryGetValue(key, out var cube))
            {
                cube = NextGenTexFile.ReadPs3Bc1Cubemap(bank.Dictionary, bank.Vram, key);
                cubes.Add(key, cube);
            }
            material.Ps3WaterReflection = cube;
        }
        return bank;
    }

    internal static (MeshChecksumTextureResolver Diffuse, byte[] Dictionary, byte[] Vram) ReadPark(
        AssetSource textures, AssetSource? textureVram, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var header = textures.ReadBytes();
        if (!NextGenTexFile.TryProbe(header, out var isPs3, out _) || !isPs3)
        {
            throw new InvalidDataException("The park requires its original PS3 texture dictionary.");
        }
        var vram = textureVram?.ReadBytes() ?? [];
        var decoded = NextGenTexFile.Parse(header, vram);
        token.ThrowIfCancellationRequested();
        if (textureVram is null && decoded.Textures.Count != 0)
        {
            throw new InvalidDataException("A PS3 dictionary without texture VRAM must be empty.");
        }
        var diffuse = FromDecoded(decoded) ?? throw new InvalidDataException(decoded.ErrorMessage ?? "The park texture dictionary is incomplete.");
        return (diffuse, header, vram);
    }

    internal static MeshChecksumTextureResolver? FromDecoded(Ps2TexResult result)
    {
        if (!result.Success)
        {
            return null;
        }

        var textures = new Dictionary<uint, Ps2Texture>();
        foreach (var texture in result.Textures)
        {
            if (texture.Pixels is null || !textures.TryAdd(texture.Checksum, texture))
            {
                return null;
            }
        }

        var pngs = new ConcurrentDictionary<uint, byte[]>();
        return checksum => textures.TryGetValue(checksum, out var texture) && texture.Pixels is { } pixels
            ? pngs.GetOrAdd(checksum, _ => ImageWriter.WritePngToMemory(texture.Width, texture.Height, pixels))
            : null;
    }
}
