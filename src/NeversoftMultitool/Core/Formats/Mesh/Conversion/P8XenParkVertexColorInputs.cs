// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Original inputs for the Xbox 360 Skate Park VertexColorOnly default pass.</summary>
internal sealed record P8XenParkVertexColorInputs(uint MaterialChecksum, uint TextureChecksum, Vector4 Pass0Color,
    Ps2Texture Image)
{
    internal static bool TryRead(NextGenXenMaterialInfo? info, out uint texture, out Vector4 color)
    {
        texture = 0;
        color = default;
        if (info is not { ShaderChecksum: 0xA61354DB, RenderState: [1, ..],
            TextureChecksums: [var diffuse], PixelProperties: [var multiplier] } || diffuse == 0 ||
            !float.IsFinite(multiplier.X) || !float.IsFinite(multiplier.Y) ||
            !float.IsFinite(multiplier.Z) || !float.IsFinite(multiplier.W))
        {
            return false;
        }
        texture = diffuse;
        color = multiplier;
        return true;
    }

    internal static void Attach(ModelDocument document, XbxScene.XbxScene scene, ArchiveAssetSource bank, CancellationToken token)
    {
        var drawn = scene.Sectors.SelectMany(s => s.Meshes).Select(m => m.MaterialChecksum).ToHashSet();
        var bindings = new List<(int Index, uint Texture, Vector4 Color)>();
        for (var i = 0; i < scene.Materials.Length; i++)
        {
            var material = scene.Materials[i];
            if (drawn.Contains(material.Checksum) && TryRead(material.NextGenXen, out var texture, out var color))
            {
                bindings.Add((i, texture, color));
            }
        }
        if (bindings.Count == 0)
        {
            return;
        }

        token.ThrowIfCancellationRequested();
        Dictionary<uint, Ps2Texture> images;
        try
        {
            var requested = bindings.Select(b => b.Texture).ToHashSet();
            images = NextGenTexFile.ReadXenonSelection(bank.ReadBytes(), requested, token).ToDictionary(t => t.Checksum);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Optional authoring sources cannot remove the park's existing vertex-color geometry.
            return;
        }

        foreach (var (index, texture, color) in bindings)
        {
            if (images.TryGetValue(texture, out var image))
            {
                document.Materials[index].P8XenVertexColor = new(scene.Materials[index].Checksum, texture, color, image);
            }
        }
    }
}

internal sealed record BlendP8XenVertexColor(string MaterialChecksum, string TextureChecksum, float[] Pass0Color, string PngPath)
{
    internal static BlendP8XenVertexColor Write(ZipArchive archive, P8XenParkVertexColorInputs source, HashSet<uint> written)
    {
        var path = $"native-p8-xen/{source.TextureChecksum:X8}.png";
        if (written.Add(source.TextureChecksum))
        {
            var image = source.Image;
            var rgba = image.Pixels ?? throw new InvalidDataException($"Missing source pixels for {source.TextureChecksum:X8}.");
            var png = ImageWriter.WritePngToMemory(image.Width, image.Height, rgba);
            using var entry = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
            entry.Write(png);
        }
        var color = source.Pass0Color;
        return new(source.MaterialChecksum.ToString("X8"), source.TextureChecksum.ToString("X8"),
            [color.X, color.Y, color.Z, color.W], path);
    }
}
