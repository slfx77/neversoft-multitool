// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Pfim;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Decodes each original DDS level without generating, filtering or recoloring a mip.</summary>
internal static class DdmNativeTexture
{
    /// <summary>Binds source provenance to all original DDS levels.</summary>
    internal static string Identity(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>Retains every authored level as lossless decoded pixels for Shared's existing upload path.</summary>
    internal static SceneImage Decode(string name, byte[] bytes, CancellationToken token)
    {
        if (DdmSourceMaterialState.ReadAlphaBits(bytes) is null)
        {
            throw new InvalidDataException("Native DDM texture decoding requires an original DXT1, DXT3, DXT5 or A8R8G8B8 DDS.");
        }
        token.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(bytes, false);
        using var image = Pfimage.FromStream(stream);
        if (image.Format != Pfim.ImageFormat.Rgba32)
        {
            throw new InvalidDataException("The original DDM DDS did not decode to BGRA32.");
        }
        var declared = Math.Max(1u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(28)));
        if (declared != image.MipMaps.Length + 1)
        {
            throw new InvalidDataException("The decoder did not retain every authored DDS mip level.");
        }
        var levels = new List<SceneImageMipLevel>(image.MipMaps.Length);
        foreach (var mip in image.MipMaps)
        {
            token.ThrowIfCancellationRequested();
            levels.Add(new SceneImageMipLevel(mip.Width, mip.Height,
                Encode(image.Data, mip.DataOffset, mip.Width, mip.Height, mip.Stride, token)));
        }
        var extras = SceneJson.Serialize(new JsonObject { ["ddmOriginalDdsSha256"] = Identity(bytes) });
        return new SceneImage(name, Encode(image.Data, 0, image.Width, image.Height, image.Stride, token), extras, levels);
    }

    private static byte[] Encode(byte[] data, int offset, int width, int height, int stride, CancellationToken token)
    {
        var rowBytes = checked(width * 4);
        if (stride < rowBytes || offset < 0 || checked(offset + (height - 1) * stride + rowBytes) > data.Length)
        {
            throw new InvalidDataException("DDS mip rows exceed the decoded source buffer.");
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var pixels = new byte[checked(rowBytes * height)];
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var source = data.AsSpan(offset + y * stride, rowBytes);
            var destination = pixels.AsSpan(y * rowBytes, rowBytes);
            for (var x = 0; x < rowBytes; x += 4)
            {
                destination[x] = source[x + 2];
                destination[x + 1] = source[x + 1];
                destination[x + 2] = source[x];
                destination[x + 3] = source[x + 3];
            }
        }
        return PngExporter.Encode(new DecodedImage(width, height, pixels), token);
    }
}
