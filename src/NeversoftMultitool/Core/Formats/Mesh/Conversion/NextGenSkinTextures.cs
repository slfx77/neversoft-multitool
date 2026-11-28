using System.Collections.Concurrent;
using NeversoftMultitool.Core.BinaryIO;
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
            AssetSource? dictionary = source switch
            {
                FileSystemAssetSource file when file.TryResolveCompanionPath(dictionaryName) is { } path =>
                    new FileSystemAssetSource(path),
                ArchiveAssetSource archive => archive.OpenSameDirectoryCompanionSource(dictionaryName),
                _ => null
            };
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

    internal static MeshChecksumTextureResolver FromPark(P8Ps3ParkSource park, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var header = park.Textures.ReadBytes();
        if (!NextGenTexFile.TryProbe(header, out var isPs3, out _) || !isPs3)
        {
            throw new InvalidDataException("The park requires its original PS3 texture dictionary.");
        }
        var decoded = NextGenTexFile.Parse(header, park.TextureVram.ReadBytes());
        token.ThrowIfCancellationRequested();
        return FromDecoded(decoded) ?? throw new InvalidDataException(decoded.ErrorMessage ?? "The park texture dictionary is incomplete.");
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
