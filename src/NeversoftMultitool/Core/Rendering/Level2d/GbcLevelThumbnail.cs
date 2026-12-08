// SPDX-License-Identifier: 0BSD
using System.Buffers;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Composes a fitted overview from bounded strips of the original GBC map art.</summary>
internal static class GbcLevelThumbnail
{
    private const int BytesPerPixel = 4;
    private const int StripRows = 16;

    internal static DecodedImage Render(GbcLevel2DSource level, int cellPixels, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellPixels);
        token.ThrowIfCancellationRequested();
        if (!level.TryGetLayerSize(Level2DLayer.Art, out var sourceWidth, out var sourceHeight))
        {
            throw new InvalidDataException("The GBC level does not provide original regional map art.");
        }

        var longest = Math.Max(sourceWidth, sourceHeight);
        if (longest <= cellPixels)
        {
            var original = new byte[checked(sourceWidth * sourceHeight * BytesPerPixel)];
            level.RenderRegion(Level2DLayer.Art, 0, 0, sourceWidth, sourceHeight, original, token);
            return ImageThumbnailFitter.Fit(new DecodedImage(sourceWidth, sourceHeight, original), cellPixels, token);
        }

        // Match the shared fitter's disjoint, alpha-weighted source boxes.
        // The largest original maps are tall enough that a full raster would cost 20 MiB.
        var scale = (double)cellPixels / longest;
        var width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var height = Math.Max(1, (int)Math.Round(sourceHeight * scale));
        var result = new byte[checked(width * height * BytesPerPixel)];
        var edges = new int[width + 1];
        for (var x = 0; x <= width; x++)
        {
            edges[x] = (int)((long)x * sourceWidth / width);
        }

        var totals = new ChannelTotals[width];
        var stride = checked(sourceWidth * BytesPerPixel);
        var strip = ArrayPool<byte>.Shared.Rent(checked(stride * Math.Min(StripRows, sourceHeight)));
        try
        {
            var top = 0;
            for (var y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                var bottom = (int)((long)(y + 1) * sourceHeight / height);
                Array.Clear(totals);
                for (var row = top; row < bottom;)
                {
                    var rows = Math.Min(StripRows, bottom - row);
                    var input = strip.AsMemory(0, rows * stride);
                    level.RenderRegion(Level2DLayer.Art, 0, row, sourceWidth, rows, input, token);
                    for (var local = 0; local < rows; local++)
                    {
                        AddRow(input.Span.Slice(local * stride, stride), edges, totals, token);
                    }
                    row += rows;
                }

                for (var x = 0; x < width; x++)
                {
                    var sum = totals[x];
                    var offset = (y * width + x) * BytesPerPixel;
                    if (sum.Alpha > 0)
                    {
                        result[offset] = (byte)(sum.Red / sum.Alpha);
                        result[offset + 1] = (byte)(sum.Green / sum.Alpha);
                        result[offset + 2] = (byte)(sum.Blue / sum.Alpha);
                    }
                    var count = (long)(bottom - top) * (edges[x + 1] - edges[x]);
                    result[offset + 3] = (byte)(sum.Alpha / count);
                }
                top = bottom;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(strip);
        }

        token.ThrowIfCancellationRequested();
        return new DecodedImage(width, height, result);
    }

    private static void AddRow(ReadOnlySpan<byte> row, ReadOnlySpan<int> edges, Span<ChannelTotals> totals,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        for (var x = 0; x < totals.Length; x++)
        {
            ref var sum = ref totals[x];
            for (var column = edges[x] * BytesPerPixel; column < edges[x + 1] * BytesPerPixel;
                 column += BytesPerPixel)
            {
                var alpha = row[column + 3];
                sum.Red += row[column] * alpha;
                sum.Green += row[column + 1] * alpha;
                sum.Blue += row[column + 2] * alpha;
                sum.Alpha += alpha;
            }
        }
    }

    private struct ChannelTotals
    {
        internal long Red;
        internal long Green;
        internal long Blue;
        internal long Alpha;
    }
}
