using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Reference/context resolution for gsdump audits: PNG paths, render
///     dimensions, embedded screenshots, and texture/transfer statistics.
/// </summary>
internal static class GsDumpAuditResolvers
{
    internal static string? ResolvePngPath(string gsPath, string? explicitPng)
    {
        if (!string.IsNullOrWhiteSpace(explicitPng))
        {
            return File.Exists(explicitPng) ? explicitPng : null;
        }

        var sibling = Path.ChangeExtension(gsPath, ".png");
        return File.Exists(sibling) ? sibling : null;
    }

    internal static (int Width, int Height) ResolveRenderDimensions(GsDumpFile dump, string? pngPath)
    {
        if (dump is { ScreenshotWidth: > 0, ScreenshotHeight: > 0 })
        {
            return (dump.ScreenshotWidth, dump.ScreenshotHeight);
        }

        if (pngPath != null)
        {
            using var input = File.OpenRead(pngPath);
            var image = ImageFrameDecoder.IdentifyHeader(input);
            return (image.Width, image.Height);
        }

        return (640, 448);
    }

    internal static (float X, float Y) ResolveCoordinateScale(GsDumpFile dump)
    {
        _ = dump;
        return (1f, 1f);
    }

    internal static bool HasEmbeddedScreenshot(GsDumpFile dump)
    {
        return dump is { ScreenshotWidth: > 0, ScreenshotHeight: > 0 } &&
               dump.ScreenshotPixels.LongLength ==
               (long)dump.ScreenshotWidth * dump.ScreenshotHeight * 4;
    }

    internal static GsDumpAuditRunner.ReferencePixels? LoadReferencePixels(GsDumpFile dump, string? pngPath)
    {
        if (HasEmbeddedScreenshot(dump))
        {
            return new GsDumpAuditRunner.ReferencePixels(
                ConvertEmbeddedScreenshotToRgba(dump),
                dump.ScreenshotWidth,
                dump.ScreenshotHeight);
        }

        if (pngPath == null)
        {
            return null;
        }

        using var input = File.OpenRead(pngPath);
        var header = ImageFrameDecoder.IdentifyHeader(input);
        var reference = ImageFrameDecoder.DecodeFirstFrame(input, header.Format, validateCompleteImage: true, skipMetadata: false);
        var pixels = reference.Pixels.ToArray();
        return new GsDumpAuditRunner.ReferencePixels(pixels, reference.Width, reference.Height);
    }

    internal static bool TryFitToReferencePresentation(
        byte[] sourcePixels,
        int width,
        int height,
        GsPixelBounds? sourceBounds,
        GsPixelBounds? referenceBounds,
        out byte[] fittedPixels)
    {
        fittedPixels = sourcePixels;
        if (sourceBounds == null || referenceBounds == null)
        {
            return false;
        }

        if (!ShouldFitToReferencePresentation(sourceBounds, referenceBounds, width, height))
        {
            return false;
        }

        var crop = new Rectangle(sourceBounds.X, sourceBounds.Y, sourceBounds.Width, sourceBounds.Height);
        var target = new Point(referenceBounds.X, referenceBounds.Y);
        using var sourceImage = Image.LoadPixelData<Rgba32>(sourcePixels, width, height);
        sourceImage.Mutate(ctx => ctx
            .Crop(crop)
            .Resize(referenceBounds.Width, referenceBounds.Height));

        using var canvas = new Image<Rgba32>(width, height, new Rgba32(0, 0, 0, 255));
        // ImageSharp invokes this callback synchronously while sourceImage is alive.
        // ReSharper disable once AccessToDisposedClosure
        canvas.Mutate(ctx => ctx.DrawImage(sourceImage, target, 1f));

        fittedPixels = new byte[width * height * 4];
        canvas.CopyPixelDataTo(fittedPixels);
        return true;
    }

    private static bool ShouldFitToReferencePresentation(
        GsPixelBounds source,
        GsPixelBounds reference,
        int width,
        int height)
    {
        if (source.Width <= 0 || source.Height <= 0 || reference.Width <= 0 || reference.Height <= 0)
        {
            return false;
        }

        var alreadyAligned =
            Math.Abs(source.X - reference.X) <= 2 &&
            Math.Abs(source.Y - reference.Y) <= 2 &&
            Math.Abs(source.Width - reference.Width) <= 2 &&
            Math.Abs(source.Height - reference.Height) <= 2;
        if (alreadyAligned)
        {
            return false;
        }

        var sourceNearlyFullWidth = source.Width >= width * 0.90;
        var referenceNearlyFullWidth = reference.Width >= width * 0.90;
        var sourceMostlyFullHeight = source.Height >= height * 0.80;
        var referenceLetterboxed = reference.Height <= source.Height - 24 && reference.Y >= 16;
        return sourceNearlyFullWidth &&
               referenceNearlyFullWidth &&
               sourceMostlyFullHeight &&
               referenceLetterboxed;
    }

    internal static byte[] ConvertEmbeddedScreenshotToRgba(GsDumpFile dump)
    {
        var rgba = new byte[dump.ScreenshotPixels.Length];
        for (var i = 0; i < dump.ScreenshotPixels.Length; i += 4)
        {
            rgba[i] = dump.ScreenshotPixels[i];
            rgba[i + 1] = dump.ScreenshotPixels[i + 1];
            rgba[i + 2] = dump.ScreenshotPixels[i + 2];
            rgba[i + 3] = 255;
        }

        return rgba;
    }

    internal static void AddCount(Dictionary<string, long> counts, string key)
    {
        counts.TryGetValue(key, out var current);
        counts[key] = current + 1;
    }

    internal static GsDumpAuditRunner.GsTextureContext? BuildTextureContext(string? texturePath)
    {
        if (string.IsNullOrWhiteSpace(texturePath))
        {
            return null;
        }

        if (!ZoneTextureCatalog.TryBuild(texturePath, out var catalog) || catalog == null)
        {
            return null;
        }

        return new GsDumpAuditRunner.GsTextureContext(catalog.CreateTextureResolver(),
            catalog.CreateDebugTex0Resolver(texturePath),
            catalog.Entries);
    }

    internal static Dictionary<string, long> BuildPacketTypeCounts(GsDumpFile dump)
    {
        return dump.Packets
            .GroupBy(static packet => packet.Kind.ToString())
            .OrderBy(static group => group.Key, StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => (long)group.Count());
    }

    internal static Dictionary<string, GsTransferStats> BuildTransferStats(GsDumpFile dump)
    {
        var stats = new Dictionary<string, GsTransferStats>(StringComparer.Ordinal);
        foreach (var packet in dump.Packets.Where(static packet => packet.Kind == GsDumpPacketKind.Transfer))
        {
            var key = packet.Path?.ToString() ?? "Unknown";
            if (!stats.TryGetValue(key, out var row))
            {
                row = new GsTransferStats();
                stats[key] = row;
            }

            row.Packets++;
            row.Bytes += packet.Data.Length;
        }

        return stats;
    }

    internal static void SaveRgba(string path, byte[] pixels, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var image = new DecodedImage(width, height, pixels.AsMemory(0, checked(width * height * 4)));
        using var output = File.Create(path);
        PngExporter.WriteAsync(image, output, CancellationToken.None).GetAwaiter().GetResult();
    }
}
