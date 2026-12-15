// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The pictures of one part, with the ones the skater replaces.</summary>
internal sealed class ThugSkaterTextures
{
    private readonly Dictionary<uint, Ps2Texture> _textures = [];

    /// <summary>Reads a part's own pictures.</summary>
    /// <param name="path">The texture dictionary, or null when the part has none.</param>
    internal ThugSkaterTextures(string? path)
    {
        if (path is null)
        {
            return;
        }

        foreach (var texture in Parse(path))
        {
            _textures.TryAdd(texture.Checksum, texture);
        }
    }

    /// <summary>Puts another picture in the place of one of the part's.</summary>
    /// <param name="old">The part's picture, as the scripts spell it.</param>
    /// <param name="picture">Makes the new picture. It is asked only when the part has the old one.</param>
    internal void Replace(string old, Func<Ps2Texture> picture)
    {
        if (Thps4ShopTextureLookup.FindSource(old, _textures.ContainsKey) is { } key)
        {
            _textures[key] = picture();
        }
    }

    /// <summary>Reads a file that holds one picture.</summary>
    internal static Ps2Texture ReadPicture(string path) => Parse(path) is [{ Pixels: not null } picture]
        ? picture
        : throw new InvalidDataException($"'{path}' does not hold one picture.");

    /// <summary>A picture, or null when the part has none of that name.</summary>
    internal Ps2Texture? Find(uint checksum) => _textures.TryGetValue(checksum, out var texture) && texture.Pixels is not null
        ? texture
        : null;

    /// <summary>Whether a picture shows anything at all. An editor layer that the player left empty has one that does not.</summary>
    internal static bool IsBlank(Ps2Texture texture)
    {
        for (var i = 3; i < texture.Pixels!.Length; i += 4)
        {
            if (texture.Pixels[i] != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Multiplies a picture with a colour, each channel up to full brightness.</summary>
    internal static byte[] Paint(byte[] pixels, Vector3 colour)
    {
        var painted = new byte[pixels.Length];
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            painted[i] = Channel(pixels[i], colour.X);
            painted[i + 1] = Channel(pixels[i + 1], colour.Y);
            painted[i + 2] = Channel(pixels[i + 2], colour.Z);
            painted[i + 3] = pixels[i + 3];
        }

        return painted;
    }

    private static byte Channel(byte value, float factor) => (byte)Math.Min(value * factor, 255);

    private static IReadOnlyList<Ps2Texture> Parse(string path)
    {
        // A layer's picture can be wholly transparent on purpose.
        var file = Ps2TexFile.Parse(File.ReadAllBytes(path), fixAllZeroAlpha: false);
        return file.Success ? file.Textures : throw new InvalidDataException($"'{path}': {file.ErrorMessage}");
    }
}
