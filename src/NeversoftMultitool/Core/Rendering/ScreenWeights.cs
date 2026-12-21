// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Rendering;

/// <summary>How much each corner of a projected triangle counts at a point of the screen.</summary>
/// <remarks>
///     Double precision is needed, not a refinement. A ground sheet that is cut at the near plane beside the eye has corners
///     millions of pixels off the screen. Single precision then left ruled holes in THPS3 Airport's runway and moved what it
///     drew by up to 15 texels.
/// </remarks>
internal readonly struct ScreenWeights
{
    private readonly double _x2;
    private readonly double _y2;
    private readonly double _w0X;
    private readonly double _w0Y;
    private readonly double _w1X;
    private readonly double _w1Y;

    internal ScreenWeights(RenderTriangle triangle)
    {
        _x2 = triangle.Sx2;
        _y2 = triangle.Sy2;
        _w0X = (double)triangle.Sy1 - triangle.Sy2;
        _w0Y = (double)triangle.Sx2 - triangle.Sx1;
        _w1X = (double)triangle.Sy2 - triangle.Sy0;
        _w1Y = (double)triangle.Sx0 - triangle.Sx2;
        Denominator = _w0X * _w1Y - _w0Y * _w1X;
    }

    /// <summary>Gets twice the signed area on the screen. Its sign is the winding.</summary>
    internal double Denominator { get; }

    /// <summary>Gives the three weights at a point, which add up to one. One below zero means the point is outside.</summary>
    internal (double W0, double W1, double W2) At(double x, double y)
    {
        var dx = x - _x2;
        var dy = y - _y2;
        var w0 = (_w0X * dx + _w0Y * dy) / Denominator;
        var w1 = (_w1X * dx + _w1Y * dy) / Denominator;
        return (w0, w1, 1d - w0 - w1);
    }
}
