// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Resolves authored texture names against the indicated part's own draws and dictionary.</summary>
internal sealed class Thps4PcSkaterArtwork(Func<string, string> requireFile)
{
    private sealed record PartTextures(Dictionary<uint, int> Owners, HashSet<uint> Used);

    // A catalog scan can encounter the same stock clothes on many skaters. Retain only their keys.
    private readonly Dictionary<(string Mesh, string Dictionary), PartTextures> _parts = [];
    private readonly HashSet<string> _checkedImages = [];

    // The retail Windows MSI File table explicitly installs Jamie Thomas's chest decal under this spelling.
    // Other stock roster selections retain their complete DAT names.
    internal static string? FindDiscAlias(string dataDirectory, string relative)
    {
        const string fullName = "CS_NN_Thomas_Tat_chest01img.dat";
        const string folder = "textures/skater_m/";
        if (!relative.Equals(folder + fullName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var alias = FileSystemAssetSource.FindRelativeFile(dataDirectory, folder + "CS_NN_Thomas_Tat_chest01img.d");
        if (alias == null)
        {
            return null;
        }
        // An unresolved full name can also be ambiguous or a link. Only use the disc spelling if the full name is absent.
        var siblings = Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(alias)!);
        return siblings.Any(path => Path.GetFileName(path).Equals(fullName, StringComparison.OrdinalIgnoreCase)) ? null : alias;
    }

    internal Thps4PcSkaterCatalog.Artwork? Resolve(Thps4PcSkaterCatalog.Part part, string name, string imageStem,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key = (part.SkinPath, part.TexturePath);
        if (!_parts.TryGetValue(key, out var textures))
        {
            var scene = Thps4PcDatSceneFile.Parse(part.SkinPath);
            var drawn = scene.Sectors.SelectMany(sector => sector.Meshes)
                .Select(mesh => mesh.MaterialChecksum).ToHashSet();
            var used = scene.Materials.Where(material => drawn.Contains(material.Checksum))
                .SelectMany(material => material.Passes).Select(pass => pass.TextureChecksum).Where(id => id != 0).ToHashSet();
            token.ThrowIfCancellationRequested();
            var dictionary = Thps4PcDatTextureFile.Parse(part.TexturePath);
            if (!dictionary.Success)
            {
                throw new InvalidDataException($"'{part.TexturePath}': {dictionary.ErrorMessage}");
            }

            var owners = dictionary.Textures.CountBy(texture => texture.Checksum).ToDictionary();
            if (used.Any(id => !owners.TryGetValue(id, out var count) || count != 1))
            {
                throw new InvalidDataException($"'{part.TexturePath}' does not supply each drawn texture exactly once.");
            }

            textures = new PartTextures(owners, used);
            _parts.Add(key, textures);
        }

        // The shop replaces an existing named texture. Campbell's hat already draws its own cap
        // artwork and has no generic cap to replace. Keep that original image in the model.
        if (FindTexture(name, textures) is not { } checksum)
        {
            return null;
        }

        var relative = imageStem.Replace('\\', '/') + "img.dat";
        var path = requireFile(relative);
        if (!_checkedImages.Contains(path))
        {
            ReadImage(path, token);
            _checkedImages.Add(path);
        }
        var sourceName = relative[..(relative.LastIndexOf('/') + 1)] + Path.GetFileName(path);
        return new Thps4PcSkaterCatalog.Artwork(part.Slot, name, sourceName, path, checksum);
    }

    internal static Ps2Texture ReadImage(string imagePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var replacement = Thps4PcDatImageFile.Parse(File.ReadAllBytes(imagePath));
        if (!replacement.Success || replacement.Textures is not [{ Pixels: not null } image])
        {
            throw new InvalidDataException($"'{Path.GetFileName(imagePath)}' is not a usable skater image. {replacement.ErrorMessage}");
        }

        token.ThrowIfCancellationRequested();
        return image;
    }

    private static uint? FindTexture(string name, PartTextures textures)
    {
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        // CTexDict::get_source_texture searches these converter key multiples in order, then its generated MIP name.
        ReadOnlySpan<uint> multipliers = [2, 3, 4, 6, 12, 8, 24];
        foreach (var spelling in new[] { name, name[..^4] + "_auto32m0.png" })
        {
            var hash = QbChecksum.HashLower(spelling);
            foreach (var multiplier in multipliers)
            {
                var checksum = unchecked(hash * multiplier);
                if (textures.Owners.TryGetValue(checksum, out var owners))
                {
                    return owners == 1 && textures.Used.Contains(checksum) ? checksum : null;
                }
            }
        }
        return null;
    }
}
