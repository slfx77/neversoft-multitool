// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Bounds the tile columns that can contain covered pixel centers in one row.</summary>
/// <remarks>The shader still evaluates exact coverage and interpolation for every surviving sample.</remarks>
internal readonly struct ThawWorldzoneTileCoverage
{
    private const int TileSize = ThawWorldzoneTileBins.TileSize;
    private readonly int _minX;
    private readonly int _minY;
    private readonly int _maxX;
    private readonly int _maxY;
    private readonly Edge _ca;
    private readonly Edge _ab;
    private readonly Edge _bc;

    internal ThawWorldzoneTileCoverage(in ThawWorldzoneGpuTriangle triangle)
    {
        _minX = triangle.MinX;
        _minY = triangle.MinY;
        _maxX = triangle.MaxX;
        _maxY = triangle.MaxY;
        _ca = new Edge(triangle.RowCa, triangle.DxCa, triangle.DyCa, triangle.MinCa);
        _ab = new Edge(triangle.RowAb, triangle.DxAb, triangle.DyAb, triangle.MinAb);
        _bc = new Edge(triangle.Area - triangle.RowCa - triangle.RowAb,
            -(long)triangle.DxCa - triangle.DxAb, -(long)triangle.DyCa - triangle.DyAb, triangle.MinBc);
    }

    internal int FirstRow => _minY / TileSize;
    internal int LastRow => _maxY / TileSize;

    internal bool TryGetColumns(int row, out int first, out int last)
    {
        first = _minX / TileSize;
        last = _maxX / TileSize;
        var top = row * TileSize;
        var y0 = Math.Max(top, _minY) - _minY;
        var y1 = Math.Min(top + TileSize - 1, _maxY) - _minY;
        return ClipColumns(_ca, y0, y1, ref first, ref last) &&
            ClipColumns(_ab, y0, y1, ref first, ref last) &&
            ClipColumns(_bc, y0, y1, ref first, ref last);
    }

    private bool ClipColumns(in Edge edge, int y0, int y1, ref int first, ref int last)
    {
        // Maximize this edge over the clipped row's sample centers before solving for X.
        var available = edge.Origin + edge.Dy * (edge.Dy >= 0 ? y1 : y0) - edge.Minimum;
        if (edge.Dx == 0)
        {
            return available >= 0;
        }

        if (edge.Dx > 0)
        {
            if (available < 0)
            {
                // An increasing edge needs a tile reaching the ceiling of -available / Dx.
                var precedingOffset = -(available + 1) / edge.Dx;
                if (precedingOffset >= _maxX - _minX)
                {
                    return false;
                }
                first = Math.Max(first, (_minX + (int)precedingOffset + 1) / TileSize);
            }
        }
        else
        {
            if (available < 0)
            {
                return false;
            }
            var lastOffset = available / -edge.Dx;
            if (lastOffset < _maxX - _minX)
            {
                last = Math.Min(last, (_minX + (int)lastOffset) / TileSize);
            }
        }

        return first <= last;
    }

    private readonly record struct Edge(long Origin, long Dx, long Dy, int Minimum);
}
