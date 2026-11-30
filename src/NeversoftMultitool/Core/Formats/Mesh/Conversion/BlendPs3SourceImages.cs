// SPDX-License-Identifier: 0BSD
using System.IO.Compression;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendPs3Sampler(string Name, int TextureUnit, string Checksum, string? Face, string? PngPath,
    int? UvInput = null);

/// <summary>Write each available decoded PS3 source image once per material, preserving unbound sampler declarations.</summary>
internal sealed class BlendPs3SourceImages(ZipArchive archive, string directory, MeshChecksumTextureResolver? textures)
{
    private readonly Dictionary<uint, string?> _paths = [];

    internal BlendPs3Sampler Write(string role, int unit, uint checksum, int? uvInput = null)
    {
        if (!_paths.TryGetValue(checksum, out var path))
        {
            if (textures?.Invoke(checksum) is { Length: > 0 } png)
            {
                path = $"{directory}/{checksum:X8}.png";
                using var stream = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
                stream.Write(png);
            }
            _paths.Add(checksum, path);
        }
        return new(role, unit, checksum.ToString("X8"), null, path, uvInput);
    }
}
