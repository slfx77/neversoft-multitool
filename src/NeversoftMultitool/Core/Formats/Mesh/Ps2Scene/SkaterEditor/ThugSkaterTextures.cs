// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The pictures of one part, with the ones the skater replaces.</summary>
internal sealed class ThugSkaterTextures
{
    private readonly Dictionary<uint, Ps2Texture> _textures = [];

    private readonly ThugSkaterSource _source;

    /// <summary>Reads a part's own pictures.</summary>
    /// <param name="source">The game's files.</param>
    /// <param name="mesh">The part, as the scripts spell it.</param>
    internal ThugSkaterTextures(ThugSkaterSource source, string mesh)
    {
        _source = source;
        foreach (var texture in source.ReadTextures(mesh))
        {
            _textures.TryAdd(texture.Checksum, texture);
        }
    }

    /// <summary>Puts another picture in the place of one of the part's.</summary>
    /// <param name="old">The part's picture, as the scripts spell it.</param>
    /// <param name="picture">Makes the new picture. It is asked only when the part has the old one.</param>
    internal void Replace(string old, Func<Ps2Texture> picture)
    {
        if (_source.FindTexture(old, _textures.ContainsKey) is { } key)
        {
            _textures[key] = picture();
        }
    }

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
}
