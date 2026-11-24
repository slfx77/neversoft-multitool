using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Applies a THPS3 PS2 indexed PNG upload in the existing level-zero raster's component format.</summary>
internal static class Thps3ProTextureUpload
{
    internal static bool TryApply(RwPs2NativeTexture target, ReadOnlyMemory<byte> png,
        [NotNullWhen(true)] out RwPs2NativeTexture? replacement, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(target);
        token.ThrowIfCancellationRequested();
        replacement = null;
        var rgb5 = target.ComponentEncoding == RwPs2TextureComponentEncoding.Rgb5A1 &&
            (target.Depth, target.RasterFormat) is (4, 0x4104) or (8, 0x2104);
        var rgba8 = target.ComponentEncoding == RwPs2TextureComponentEncoding.Rgba8 &&
            (target.Depth, target.RasterFormat) is (4, 0x4504) or (8, 0x2504);
        if (!rgb5 && !rgba8)
        {
            reason = $"The outfit texture '{target.Name}' has an unsupported PS2 upload format 0x{target.RasterFormat:X4}.";
            return false;
        }

        // SLUS_200.13: 122EAC..122EE4 checks both dimensions before 122F00 writes the same raster.
        // 2C8C50..2C8E34 selects the conversion from the original raster and the decoded image depths.
        var header = png.Span;
        if (header.Length < 33 || !PngExporter.IsPng(header) || !header.Slice(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadInt32BigEndian(header[16..]) != target.Width ||
            BinaryPrimitives.ReadInt32BigEndian(header[20..]) != target.Height ||
            header[24] != target.Depth || header[25] != 3)
        {
            reason = $"Replacement for '{target.Name}' must be an indexed {target.Width}×{target.Height}, {target.Depth}-bit PNG.";
            return false;
        }

        using var input = MemoryMarshal.TryGetArray(png, out var data) && data.Array is not null
            ? new MemoryStream(data.Array, data.Offset, data.Count, writable: false)
            : new MemoryStream(png.ToArray(), writable: false);
        // The original PNG reader copies PLTE and tRNS bytes directly (2A4668..2A4714).
        var decoded = StandardImageFile.Parse(input, token);
        if (!decoded.Success || decoded.Textures[0].Pixels is not { } pixels)
        {
            reason = decoded.ErrorMessage ?? "The replacement PNG has no decoded pixels.";
            return false;
        }

        // The RGB5A1 palette paths (2C8920/2C8A08) take the high bits. The RGBA8 paths
        // (2C8994/2C8A98) copy RGB and take the top byte of alpha * 0x808081, i.e. floor(alpha * 128 / 255).
        var stride = target.Width * 4;
        for (var row = 0; row < pixels.Length; row += stride)
        {
            token.ThrowIfCancellationRequested();
            for (var i = row; i < row + stride; i += 4)
            {
                if (rgb5)
                {
                    pixels[i] >>= 3;
                    pixels[i + 1] >>= 3;
                    pixels[i + 2] >>= 3;
                    pixels[i + 3] >>= 7;
                }
                else
                {
                    pixels[i + 3] = (byte)(pixels[i + 3] * 128 / 255);
                }
            }
        }
        token.ThrowIfCancellationRequested();
        replacement = target with { Pixels = pixels };
        reason = null;
        return true;
    }
}
