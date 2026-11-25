// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using ParsedScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Decodes each selected part's own texture bank and applies its declared board replacements.</summary>
internal static class Thug2XbxSkaterArtwork
{
    internal static Dictionary<uint, Ps2Texture> Read(ParsedScene scene, Thug2XbxSkaterAssets.Asset source,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var decoded = XbxTexFile.Parse(source.Bytes);
        if (!decoded.Success)
        {
            throw new InvalidDataException($"'{source.Source}': {decoded.ErrorMessage}");
        }
        var textures = new Dictionary<uint, Ps2Texture>();
        foreach (var texture in decoded.Textures)
        {
            token.ThrowIfCancellationRequested();
            // Match the ordinary native dictionary's first-authored occurrence policy.
            textures.TryAdd(texture.Checksum, texture);
        }
        var materials = new Dictionary<uint, XbxMaterial>();
        foreach (var material in scene.Materials)
        {
            if (!materials.TryAdd(material.Checksum, material))
            {
                throw new InvalidDataException($"'{source.Source}' accompanies ambiguous material definitions.");
            }
        }
        foreach (var mesh in scene.Sectors.SelectMany(sector => sector.Meshes))
        {
            token.ThrowIfCancellationRequested();
            if (mesh.Vertices.Length < 3 || mesh.FaceIndices.Length < 3)
            {
                continue;
            }
            if (!materials.TryGetValue(mesh.MaterialChecksum, out var material))
            {
                throw new InvalidDataException($"'{source.Source}' accompanies a draw with no material.");
            }
            foreach (var pass in material.Passes)
            {
                if (pass.TextureChecksum != 0 && (!textures.TryGetValue(pass.TextureChecksum, out var texture)
                    || texture.Pixels is null || texture.Width <= 0 || texture.Height <= 0
                    || texture.Pixels.LongLength != (long)texture.Width * texture.Height * 4))
                {
                    throw new InvalidDataException($"'{source.Source}' does not supply texture 0x{pass.TextureChecksum:X8}.");
                }
            }
        }
        return textures;
    }

    internal static void Replace(Dictionary<uint, Ps2Texture> textures, Thug2XbxSkaterRecipe.Artwork? declaration,
        Thug2XbxSkaterAssets.Asset? source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (declaration is null && source is null)
        {
            return;
        }
        if (declaration is null || source is null || FindTexture(declaration.ReplaceTexture, textures) is not { } key)
        {
            throw new InvalidDataException("The declared THUG2 board replacement does not identify an owned source texture.");
        }
        var decoded = XbxImgFile.Parse(source.Bytes);
        if (!decoded.Success || decoded.Textures is not [{ Pixels: not null } image]
            || image.Width <= 0 || image.Height <= 0 || image.Pixels.LongLength != (long)image.Width * image.Height * 4)
        {
            throw new InvalidDataException($"'{source.Source}' is not a complete Xbox/Windows board image.");
        }
        token.ThrowIfCancellationRequested();
        textures[key] = image;
    }

    private static uint? FindTexture(string name, Dictionary<uint, Ps2Texture> textures)
    {
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        // CTexDict::get_source_texture in the original source checks these converter multipliers
        // in order, first for the declared spelling and then for the generated mip-zero spelling.
        ReadOnlySpan<uint> multipliers = [2, 3, 4, 6, 12, 8, 24];
        for (var spelling = 0; spelling < 2; spelling++)
        {
            var hash = QbChecksum.HashLower(spelling == 0 ? name : name[..^4] + "_auto32m0.png");
            foreach (var multiplier in multipliers)
            {
                var key = unchecked(hash * multiplier);
                if (textures.ContainsKey(key))
                {
                    return key;
                }
            }
        }
        return null;
    }
}
