// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Decodes a GLB-owned Wii mip chain only when its dimensions and original mip zero agree.</summary>
internal sealed class WiiGxAuthoredMipLoader(ModelRoot model)
{
    private readonly Dictionary<(int Texture, int Chain, int MaxMip), DecodedImage[]> _images = [];

    internal DecodedImage[]? Read(Texture texture, int chainId, int maxMip)
    {
        if (!ReferenceEquals(texture.LogicalParent, model) || maxMip is < 0 or > 10)
        {
            return null;
        }
        var key = (texture.LogicalIndex, chainId, maxMip);
        if (_images.TryGetValue(key, out var cached))
        {
            return cached;
        }
        var levels = ReadImages(texture, chainId, maxMip);
        if (levels is not null)
        {
            _images.Add(key, levels);
        }
        return levels;
    }

    private DecodedImage[]? ReadImages(Texture texture, int chainId, int maxMip)
    {
        if (texture.PrimaryImage?.Content is not { Content.IsEmpty: false } top ||
            !PngSize(top.Content.Span, out var width, out var height))
        {
            return null;
        }
        var result = new DecodedImage[maxMip + 1];
        if (maxMip > 0)
        {
            if (model.DefaultScene?.Extras is not JsonObject sceneExtras ||
                sceneExtras[WiiGxCoverageMipExport.LibraryKey] is not JsonObject library ||
                !Value(library["version"], out int version) || version != 1 ||
                library["chains"] is not JsonArray { Count: <= 4096 } chains)
            {
                return null;
            }
            JsonArray? found = null;
            foreach (var entry in chains)
            {
                if (entry is JsonObject item && Value(item["id"], out int id) && id == chainId)
                {
                    if (found is not null || item["levels"] is not JsonArray levels || levels.Count != result.Length)
                    {
                        return null;
                    }
                    found = levels;
                }
            }
            if (found is null)
            {
                return null;
            }
            for (int i = 0; i < result.Length; i++)
            {
                if (found[i] is not JsonObject item || !Value(item["width"], out int w) || w != Math.Max(1, width >> i) ||
                    !Value(item["height"], out int h) || h != Math.Max(1, height >> i) ||
                    !Value(item["png"], out string? png) || png is not { Length: > 0 and <= 11_184_812 })
                {
                    return null;
                }
                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(png);
                }
                catch (FormatException)
                {
                    return null;
                }
                if (!PngSize(bytes, out int actualWidth, out int actualHeight) || actualWidth != w || actualHeight != h ||
                    (i == 0 && !bytes.AsSpan().SequenceEqual(top.Content.Span)))
                {
                    return null;
                }
                result[i] = GlbModelLoader.DecodeImage(bytes);
            }
        }
        else
        {
            result[0] = GlbModelLoader.DecodeImage(top.Content);
        }
        return result;
    }

    private static bool PngSize(ReadOnlySpan<byte> bytes, out int width, out int height)
    {
        width = height = 0;
        if (bytes.Length is < 33 or > 8 * 1024 * 1024 ||
            BinaryPrimitives.ReadUInt64BigEndian(bytes) != 0x89504E470D0A1A0A ||
            !bytes[12..16].SequenceEqual("IHDR"u8))
        {
            return false;
        }
        width = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        height = BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
        return width is > 0 and <= 1024 && height is > 0 and <= 1024 &&
               BitOperations.IsPow2(width) && BitOperations.IsPow2(height);
    }

    private static bool Value<T>(JsonNode? node, out T value)
    {
        if (node is JsonValue json && json.TryGetValue(out value!))
        {
            return true;
        }
        value = default!;
        return false;
    }
}
