// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>Draws the material footprint and curved collision lattice in registered artwork pixel coordinates.</summary>
internal static class GbaCollisionArtOverlay
{
    /// <summary>Tints the owned art buffer in place, preserving its alpha. Returns the number of omitted boundary cells.</summary>
    internal static int Draw(ReadOnlySpan<byte> rom, IGbaCollisionGrid grid, (double X, double Y) origin,
        int artWidth, int artHeight, byte[] rgba)
    {
        const int n = GbaCollisionRenderer.SubDivisions;
        var step = n + 1;
        var omitted = 0;

        for (var gy = 0; gy < grid.Height; gy++)
        {
            for (var gx = 0; gx < grid.Width; gx++)
            {
                if (GbaCollisionRenderer.IsOutOfBounds(rom, grid, gx, gy))
                {
                    omitted++;
                    continue;
                }

                var samples = grid.SampleCell(rom, gx, gy, step);
                var tint = GbaCollisionRenderer.MaterialColor(grid.SurfaceAt(gx, gy));

                (double X, double Y) At(int i, int j)
                {
                    var (wx, wy) = GbaLevelArtProjection.CellSamplePosition(gx, gy, i, j, n);
                    return GbaLevelArtProjection.Project(
                        origin, wx, wy, samples[j * step + i] / GbaCollisionRenderer.Fixed);
                }

                // Tint the cell's curved footprint.
                for (var j = 0; j < n; j++)
                {
                    for (var i = 0; i < n; i++)
                    {
                        BlendQuad(rgba, artWidth, artHeight, [At(i, j), At(i + 1, j), At(i + 1, j + 1), At(i, j + 1)],
                            tint, 0.30);
                    }
                }

                // Lattice: the two near edges of every cell (shared edges are then drawn
                // exactly once), plus the far edges along the grid boundary.
                for (var t = 0; t < n; t++)
                {
                    BlendLine(rgba, artWidth, artHeight, At(t, 0), At(t + 1, 0), 0.45);
                    BlendLine(rgba, artWidth, artHeight, At(0, t), At(0, t + 1), 0.45);
                    if (gy == grid.Height - 1)
                    {
                        BlendLine(rgba, artWidth, artHeight, At(t, n), At(t + 1, n), 0.45);
                    }

                    if (gx == grid.Width - 1)
                    {
                        BlendLine(rgba, artWidth, artHeight, At(n, t), At(n, t + 1), 0.45);
                    }
                }
            }
        }

        return omitted;
    }

    // Alpha-blend a convex quad's interior into the RGBA buffer.
    private static void BlendQuad(
        byte[] rgba, int width, int height, ReadOnlySpan<(double X, double Y)> pts, Vector3 tint, double alpha)
    {
        double yMin = double.MaxValue, yMax = double.MinValue;
        foreach (var p in pts)
        {
            yMin = Math.Min(yMin, p.Y);
            yMax = Math.Max(yMax, p.Y);
        }

        var y0 = Math.Max(0, (int)Math.Ceiling(yMin));
        var y1 = Math.Min(height - 1, (int)Math.Floor(yMax));
        Span<double> xs = stackalloc double[8];
        for (var y = y0; y <= y1; y++)
        {
            var scanY = y + 0.5;
            var count = 0;
            for (var e = 0; e < pts.Length; e++)
            {
                var a = pts[e];
                var b = pts[(e + 1) % pts.Length];
                if ((a.Y <= scanY && b.Y > scanY) || (b.Y <= scanY && a.Y > scanY))
                {
                    xs[count++] = a.X + (scanY - a.Y) / (b.Y - a.Y) * (b.X - a.X);
                }
            }

            if (count < 2)
            {
                continue;
            }

            xs[..count].Sort();
            for (var i = 0; i + 1 < count; i += 2)
            {
                var xStart = Math.Max(0, (int)Math.Ceiling(xs[i] - 0.5));
                var xEnd = Math.Min(width - 1, (int)Math.Floor(xs[i + 1] - 0.5));
                for (var x = xStart; x <= xEnd; x++)
                {
                    BlendPixel(rgba, (y * width + x) * 4, tint, alpha);
                }
            }
        }
    }

    // Alpha-blend a 1px line (DDA) into the RGBA buffer, dark ink.
    private static void BlendLine(
        byte[] rgba, int width, int height, (double X, double Y) a, (double X, double Y) b, double alpha)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y))));
        var ink = new Vector3(16, 16, 20);
        var lastX = int.MinValue;
        var lastY = int.MinValue;
        for (var s = 0; s <= steps; s++)
        {
            var t = (double)s / steps;
            var x = (int)Math.Round(a.X + (b.X - a.X) * t);
            var y = (int)Math.Round(a.Y + (b.Y - a.Y) * t);
            if (x == lastX && y == lastY)
            {
                continue;
            }

            lastX = x;
            lastY = y;
            if (x < 0 || x >= width || y < 0 || y >= height)
            {
                continue;
            }

            BlendPixel(rgba, (y * width + x) * 4, ink, alpha);
        }
    }

    private static void BlendPixel(byte[] rgba, int offset, Vector3 tint, double alpha)
    {
        rgba[offset] = (byte)Math.Clamp(rgba[offset] * (1 - alpha) + tint.X * alpha, 0, 255);
        rgba[offset + 1] = (byte)Math.Clamp(rgba[offset + 1] * (1 - alpha) + tint.Y * alpha, 0, 255);
        rgba[offset + 2] = (byte)Math.Clamp(rgba[offset + 2] * (1 - alpha) + tint.Z * alpha, 0, 255);
    }
}
