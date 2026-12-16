using NeversoftMultitool.Core.Formats.Archives;
using Pfim;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh;

/// <summary>
///     Handles texture discovery, loading, DDS decoding, and luminance-to-alpha conversion
///     for mesh conversion pipelines.
/// </summary>
internal static class MeshTextureHelper
{
    /// <summary>
    ///     Builds a list of directories to search for texture files, given a base texture path
    ///     and an optional DDM name for subdirectory matching.
    /// </summary>
    internal static List<string> BuildTextureSearchPaths(string? texturePath, string? ddmName)
    {
        var dirs = new List<string>();
        if (string.IsNullOrEmpty(texturePath))
        {
            return dirs;
        }

        // DDX extraction creates subdirectories matching DDM name (e.g. textures/skware/)
        if (!string.IsNullOrEmpty(ddmName))
        {
            // DDX archive extraction nests: DDX/<name>/<name>/*.DDS
            var nestedDir = Path.Combine(texturePath, ddmName, ddmName);
            if (Directory.Exists(nestedDir))
            {
                dirs.Add(nestedDir);
            }

            var subDir = Path.Combine(texturePath, ddmName);
            if (Directory.Exists(subDir))
            {
                dirs.Add(subDir);
            }
        }

        // Also search the root texture directory
        if (Directory.Exists(texturePath))
        {
            dirs.Add(texturePath);
        }

        return dirs;
    }

    /// <summary>
    ///     Loads DDX texture archives for a level (both base and _o variant).
    /// </summary>
    internal static Dictionary<string, byte[]>? LoadDdxTextures(string? ddxPath, string levelName)
    {
        if (string.IsNullOrEmpty(ddxPath) || !Directory.Exists(ddxPath))
        {
            return null;
        }

        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        // Try level DDX
        var levelDdx = FindCompanionFile(ddxPath, levelName, ".ddx");
        if (levelDdx != null)
        {
            MergeDdxEntries(result, DdxArchive.ReadAllEntries(levelDdx));
        }

        // Try objects DDX
        var objectsDdx = FindCompanionFile(ddxPath, levelName + "_o", ".ddx");
        if (objectsDdx != null)
        {
            MergeDdxEntries(result, DdxArchive.ReadAllEntries(objectsDdx));
        }

        return result.Count > 0 ? result : null;
    }

    /// <summary>
    ///     Searches DDX cache and texture directories for a matching texture.
    ///     DDS files are decoded and converted to PNG bytes in memory.
    /// </summary>
    internal static (byte[] Bytes, bool HasAlpha)? LoadTexture(
        List<string> textureDirs, string textureName,
        IReadOnlyDictionary<string, byte[]>? ddxTextures)
    {
        // Check DDX in-memory cache first
        if (ddxTextures != null && ddxTextures.TryGetValue(textureName, out var ddsBytes))
        {
            using var ms = new MemoryStream(ddsBytes);
            return DecodeDdsToPng(ms);
        }

        // Search directories
        foreach (var dir in textureDirs)
        {
            // Try PNG first so exporters can embed texture bytes directly.
            var pngFiles = Directory.GetFiles(dir, textureName + ".png",
                new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive });
            if (pngFiles.Length > 0)
            {
                var pngBytes = File.ReadAllBytes(pngFiles[0]);
                return (pngBytes, HasNonOpaqueAlpha(pngBytes));
            }

            // Try DDS (decode to PNG)
            var ddsFiles = Directory.GetFiles(dir, textureName + ".dds",
                new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive });
            if (ddsFiles.Length > 0)
            {
                return DecodeDdsToPng(ddsFiles[0]);
            }
        }

        return null;
    }

    /// <summary>Uses Shared's encoded root-frame alpha scan while retaining NMT's advisory failure policy.</summary>
    /// <param name="pngBytes">The original encoded bytes returned unchanged to the texture consumer.</param>
    /// <returns>Whether a decoded root-frame pixel is nonopaque, or false when alpha discovery fails.</returns>
    private static bool HasNonOpaqueAlpha(byte[] pngBytes)
    {
        try
        {
            return PngExporter.HasTransparentPixel(pngBytes);
        }
        catch
        {
            // Alpha discovery is advisory. Preserve the historical behavior
            // for malformed PNGs: return their raw bytes and let the eventual
            // exporter remain responsible for accepting or rejecting them.
            return false;
        }
    }

    /// <summary>
    ///     Converts a texture for additive blend approximation in portable outputs.
    ///     Converts texture to white RGB with luminance-derived alpha.
    ///     Dark pixels become transparent (invisible, like additive black)
    ///     and bright pixels become white with proportional opacity.
    ///     Existing alpha is used as a multiplier (for DXT3/DXT5 textures
    ///     where alpha may mask out parts of the glow independently).
    /// </summary>
    internal static byte[] ConvertLuminanceToAlpha(byte[] pngBytes)
    {
        return PngExporter.TransformRootRgba8(pngBytes, static (_, _, memory) =>
        {
            var pixels = memory.Span;
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                var luminance = (pixels[offset] * 77 + pixels[offset + 1] * 150 + pixels[offset + 2] * 29) >> 8;
                var alpha = luminance * pixels[offset + 3] / 255;
                pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = 255;
                pixels[offset + 3] = (byte)alpha;
            }
        });
    }

    /// <summary>
    ///     Converts an additive texture into a portable alpha-blend approximation
    ///     while preserving source hue. The source contribution is represented as
    ///     RGB plus alpha: alpha = max(src.rgb), RGB = src.rgb / alpha.
    /// </summary>
    internal static byte[] ConvertAdditiveBlendTexture(byte[] pngBytes)
    {
        return PngExporter.TransformRootRgba8(pngBytes, static (_, _, memory) =>
        {
            var pixels = memory.Span;
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                var maxChannel = Math.Max(pixels[offset], Math.Max(pixels[offset + 1], pixels[offset + 2]));
                if (maxChannel == 0 || pixels[offset + 3] == 0)
                {
                    pixels.Slice(offset, 4).Clear();
                    continue;
                }
                var alpha = (byte)(maxChannel * pixels[offset + 3] / 255);
                for (var channel = 0; channel < 3; channel++)
                    pixels[offset + channel] = (byte)Math.Min(255, pixels[offset + channel] * 255 / maxChannel);
                pixels[offset + 3] = alpha;
            }
        });
    }

    /// <summary>Takes the transparency from a picture. Only what fails the alpha test stays away.</summary>
    /// <param name="pngBytes">The picture.</param>
    /// <param name="cutoff">The least alpha that passes, from 0 to 255.</param>
    internal static byte[] MakeSolid(byte[] pngBytes, int cutoff)
    {
        return PngExporter.TransformRootRgba8(pngBytes, (_, _, memory) =>
        {
            var pixels = memory.Span;
            for (var offset = 3; offset < pixels.Length; offset += 4)
            {
                pixels[offset] = pixels[offset] >= cutoff ? (byte)255 : (byte)0;
            }
        });
    }

    internal static byte[] ScaleTextureAlpha(byte[] pngBytes, float scale)
    {
        return PngExporter.TransformRootRgba8(pngBytes, (_, _, memory) =>
        {
            var pixels = memory.Span;
            for (var offset = 3; offset < pixels.Length; offset += 4)
                pixels[offset] = (byte)Math.Clamp((int)MathF.Round(pixels[offset] * scale), 0, 255);
        });
    }

    /// <summary>
    ///     Detects magenta (255, 0, 255) color-key backgrounds in textures and converts
    ///     them to alpha transparency. Uses Manhattan distance from magenta so antialiased
    ///     edges get smooth alpha gradients instead of hard pink fringing.
    ///     Only modifies textures that contain at least one exact magenta pixel.
    /// </summary>
    /// <returns>Processed PNG bytes and whether the texture has any alpha content.</returns>
    internal static (byte[] Bytes, bool HasAlpha) ApplyColorKey(byte[] pngBytes)
    {
        var hasAlpha = false;
        var encoded = PngExporter.TransformRootRgba8(pngBytes, (_, _, memory) =>
        {
            var pixels = memory.Span;
            var (hasMagenta, hasExistingAlpha) = ScanForColorKey(pixels);
            hasAlpha = hasExistingAlpha;
            if (!hasMagenta) return;
            hasAlpha = true;
            // Keep the existing Manhattan-distance antialiasing ramp and authored-alpha multiplier.
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                var distance = 255 - pixels[offset] + pixels[offset + 1] + (255 - pixels[offset + 2]);
                var alpha = Math.Min(Math.Clamp(distance * 4, 0, 255), pixels[offset + 3]);
                if (alpha == 0) pixels.Slice(offset, 4).Clear();
                else pixels[offset + 3] = (byte)alpha;
            }
        });
        return (encoded, hasAlpha);
    }

    /// <summary>
    ///     Applies the exact magenta cutout pixels from a separate source image to a
    ///     decoded texture. THPS1 keeps the skateboard wheel/truck cutout in its
    ///     <c>w_*.bmp</c>/<c>wt*.bmp</c> equipment assets even when the copy embedded
    ///     in a character PSX has an opaque palette. This transfers only that authored
    ///     mask; it does not infer transparency from black pixels.
    /// </summary>
    internal static (byte[] Bytes, bool Applied) ApplyExternalMagentaMask(
        byte[] pngBytes,
        byte[] maskImageBytes)
    {
        var applied = false;
        var encoded = PngExporter.TransformRootRgba8(pngBytes, (width, height, memory) =>
        {
            if (!ImageFrameDecoder.TryDetectFormat(maskImageBytes, out var format))
                throw new InvalidDataException("The external texture mask has no recognized image format.");
            using var input = new MemoryStream(maskImageBytes, writable: false);
            var mask = ImageFrameDecoder.DecodeFirstFrame(input, format!, validateCompleteImage: true, skipMetadata: false);
            if (width != mask.Width || height != mask.Height) return;
            var pixels = memory.Span;
            var maskPixels = mask.Pixels.Span;
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                if (maskPixels[offset] != 255 || maskPixels[offset + 1] != 0 || maskPixels[offset + 2] != 255)
                    continue;
                pixels.Slice(offset, 4).Clear();
                applied = true;
            }
        });
        return (encoded, applied);
    }

    /// <summary>Scans an image for exact magenta pixels and any existing alpha content.</summary>
    private static (bool HasMagenta, bool HasExistingAlpha) ScanForColorKey(ReadOnlySpan<byte> pixels)
    {
        var hasExistingAlpha = false;
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            hasExistingAlpha |= pixels[offset + 3] < 255;
            if (pixels[offset] == 255 && pixels[offset + 1] == 0 && pixels[offset + 2] == 255)
                return (true, hasExistingAlpha);
        }
        return (false, hasExistingAlpha);
    }

    /// <summary>
    ///     Converts a texture for additive/subtractive blend approximation in glTF.
    ///     Sets alpha = max(R,G,B) (luminance) and RGB = specified color.
    ///     Additive (r=255,g=255,b=255): bright areas render as opaque white overlay, dark = transparent.
    ///     Subtractive (r=0,g=0,b=0): bright areas render as dark shadow overlay, dark = transparent.
    /// </summary>
    internal static byte[] ConvertBlendTexture(byte[] pngBytes, byte r, byte g, byte b)
    {
        return PngExporter.TransformRootRgba8(pngBytes, (_, _, memory) =>
        {
            var pixels = memory.Span;
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                var luminance = Math.Max(pixels[offset], Math.Max(pixels[offset + 1], pixels[offset + 2]));
                var alpha = (byte)(luminance * pixels[offset + 3] / 255);
                pixels[offset] = r;
                pixels[offset + 1] = g;
                pixels[offset + 2] = b;
                pixels[offset + 3] = alpha;
            }
        });
    }

    internal static string? FindCompanionFile(string directory, string stem, string extension)
    {
        var files = Directory.GetFiles(directory, stem + extension,
            new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive });
        return files.Length > 0 ? files[0] : null;
    }

    private static void MergeDdxEntries(Dictionary<string, byte[]> target, Dictionary<string, byte[]> source)
    {
        foreach (var (name, bytes) in source)
        {
            target.TryAdd(name, bytes);
        }
    }

    /// <summary>
    ///     Decodes a DDS file to PNG bytes using Pfim for DXT decompression
    ///     and ImageSharp for PNG encoding.
    /// </summary>
    private static (byte[] Bytes, bool HasAlpha)? DecodeDdsToPng(string ddsPath)
    {
        try
        {
            using var image = Pfimage.FromFile(ddsPath);
            return EncodePfimToPng(image);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     Decodes DDS bytes from a stream to PNG bytes.
    /// </summary>
    private static (byte[] Bytes, bool HasAlpha)? DecodeDdsToPng(Stream ddsStream)
    {
        try
        {
            using var image = Pfimage.FromStream(ddsStream);
            return EncodePfimToPng(image);
        }
        catch
        {
            return null;
        }
    }

    private static (byte[] Bytes, bool HasAlpha)? EncodePfimToPng(IImage image)
    {
        if (image.Format == ImageFormat.Rgba32)
        {
            // Check if any pixel actually has non-opaque alpha (BGRA layout: alpha at offset 3)
            var hasAlpha = false;
            var data = image.Data;
            var stride = image.Stride;
            for (var y = 0; y < image.Height && !hasAlpha; y++)
            {
                var rowStart = y * stride;
                for (var x = 0; x < image.Width; x++)
                {
                    if (data[rowStart + x * 4 + 3] < 255)
                    {
                        hasAlpha = true;
                        break;
                    }
                }
            }

            return (EncodePackedPfimPixels(image, 4), hasAlpha);
        }

        if (image.Format == ImageFormat.Rgb24)
        {
            return (EncodePackedPfimPixels(image, 3), false);
        }

        return null;
    }

    /// <summary>Preserves the former packed BGR/BGRA pixel import; the separate advisory alpha scan still uses source stride.</summary>
    private static byte[] EncodePackedPfimPixels(IImage image, int sourcePixelBytes)
    {
        var count = checked(image.Width * image.Height);
        var source = image.Data.AsSpan(0, checked(count * sourcePixelBytes));
        var pixels = new byte[checked(count * 4)];
        for (var index = 0; index < count; index++)
        {
            var input = index * sourcePixelBytes;
            var output = index * 4;
            pixels[output] = source[input + 2];
            pixels[output + 1] = source[input + 1];
            pixels[output + 2] = source[input];
            pixels[output + 3] = sourcePixelBytes == 4 ? source[input + 3] : (byte)255;
        }
        return PngExporter.Encode(new DecodedImage(image.Width, image.Height, pixels));
    }

}
