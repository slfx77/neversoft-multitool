// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendPs3Sampler(string Name, int TextureUnit, string Checksum, string? Face, string? PngPath,
    int? UvInput = null);

/// <summary>Write each available decoded PS3 source image once per material, preserving unbound sampler declarations.</summary>
internal sealed class BlendPs3SourceImages(ZipArchive archive, string directory, MeshChecksumTextureResolver? textures)
{
    private static readonly string[] CubeFaces = ["+X", "-X", "+Y", "-Y", "+Z", "-Z"];
    private readonly Dictionary<uint, string?> _paths = [];
    private readonly HashSet<uint> _writtenCubes = [];

    internal BlendPs3Sampler Write(string role, int unit, uint checksum, int? uvInput = null)
    {
        if (!_paths.TryGetValue(checksum, out var path))
        {
            if (textures?.Invoke(checksum) is { Length: > 0 } png)
            {
                path = $"{directory}/{checksum:X8}.png";
                Save(path, png);
            }
            _paths.Add(checksum, path);
        }
        return new(role, unit, checksum.ToString("X8"), null, path, uvInput);
    }

    internal BlendPs3Sampler[] WriteCubemap(string role, int unit, uint checksum, Ps3Bc1Cubemap? cube)
    {
        var key = checksum.ToString("X8");
        if (cube is not { ChannelRemap: 0xAAE4 } || cube.Checksum != checksum)
        {
            return [new(role, unit, key, null, null)];
        }

        var writeFaces = _writtenCubes.Add(checksum);
        var samplers = new BlendPs3Sampler[CubeFaces.Length];
        for (var face = 0; face < CubeFaces.Length; face++)
        {
            var path = $"{directory}/{key}-{face}.png";
            if (writeFaces)
            {
                var rgba = DxtDecoder.DecodeDxt1(cube.GetFace(face).Span, cube.Size, cube.Size);
                Save(path, ImageWriter.WritePngToMemory(cube.Size, cube.Size, rgba));
            }
            samplers[face] = new(role, unit, key, CubeFaces[face], path);
        }
        return samplers;
    }

    private void Save(string path, byte[] png)
    {
        using var stream = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
        stream.Write(png);
    }
}
