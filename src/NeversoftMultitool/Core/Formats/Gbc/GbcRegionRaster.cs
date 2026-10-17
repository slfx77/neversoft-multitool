using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Gbc;

/// <summary>Initializes borrowed regional RGBA storage and copies only the intersecting pixels of a decoded hardware cell.</summary>
internal static class GbcRegionRaster
{
    /// <summary>Validates one packed destination and initializes every requested pixel, including right and bottom padding.</summary>
    /// <param name="left">The nonnegative source-space left edge.</param>
    /// <param name="top">The nonnegative source-space top edge.</param>
    /// <param name="width">The positive destination width and packed row stride in pixels.</param>
    /// <param name="height">The positive destination height in pixels.</param>
    /// <param name="destination">Exactly width times height times four borrowed RGBA bytes.</param>
    /// <param name="token">Cancels initialization between bounded byte windows.</param>
    /// <returns>The requested source-space rectangle, whose complete output was initialized to transparent black.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A coordinate is negative, a dimension is nonpositive or a far edge exceeds Int32.</exception>
    /// <exception cref="ArgumentException">The packed byte count exceeds Int32 or differs from the destination extent.</exception>
    /// <exception cref="OperationCanceledException">Initialization is canceled; the caller must discard partially initialized bytes.</exception>
    internal static Rectangle Initialize(int left, int top, int width, int height,
        Memory<byte> destination, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(left);
        ArgumentOutOfRangeException.ThrowIfNegative(top);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if ((long)left + width > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "The requested region's right edge exceeds Int32.");
        }
        if ((long)top + height > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "The requested region's bottom edge exceeds Int32.");
        }
        var pixels = (long)width * height;
        if (pixels > int.MaxValue / 4 || destination.Length != pixels * 4)
        {
            throw new ArgumentException("Regional RGBA storage must match the exact packed pixel extent.",
                nameof(destination));
        }
        token.ThrowIfCancellationRequested();
        var output = destination.Span;
        const int windowBytes = 64 * 1024;
        for (var offset = 0; offset < output.Length; offset += Math.Min(windowBytes, output.Length - offset))
        {
            token.ThrowIfCancellationRequested();
            output.Slice(offset, Math.Min(windowBytes, output.Length - offset)).Clear();
        }
        token.ThrowIfCancellationRequested();
        return new Rectangle(left, top, width, height);
    }

    /// <summary>Copies one already decoded cell to its intersecting packed destination rows without retaining either buffer.</summary>
    /// <param name="cell">The complete row-major eight-by-eight decoded cell.</param>
    /// <param name="cellLeft">The cell's original source-space left edge.</param>
    /// <param name="cellTop">The cell's original source-space top edge.</param>
    /// <param name="region">The validated requested source-space rectangle.</param>
    /// <param name="destination">The initialized exact packed RGBA region.</param>
    /// <param name="token">Cancels between the at-most-eight copied pixel rows.</param>
    /// <exception cref="OperationCanceledException">Copying is canceled; the caller must discard partial destination pixels.</exception>
    internal static void CopyCell(ReadOnlySpan<Rgba32> cell, int cellLeft, int cellTop,
        Rectangle region, Span<byte> destination, CancellationToken token)
    {
        var left = Math.Max(cellLeft, region.Left);
        var top = Math.Max(cellTop, region.Top);
        var right = Math.Min(cellLeft + 8, region.Right);
        var bottom = Math.Min(cellTop + 8, region.Bottom);
        for (var y = top; y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = left; x < right; x++)
            {
                var color = cell[(y - cellTop) * 8 + x - cellLeft];
                var offset = ((y - region.Top) * region.Width + x - region.Left) * 4;
                destination[offset] = color.R;
                destination[offset + 1] = color.G;
                destination[offset + 2] = color.B;
                destination[offset + 3] = color.A;
            }
        }
    }
}
