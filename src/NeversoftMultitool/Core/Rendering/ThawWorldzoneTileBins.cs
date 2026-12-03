// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Stores compact 8×8 tile lists in the order that the prepared draws emitted triangles.</summary>
/// <remarks>Each tile header contains an absolute word offset and count. The following words are triangle indices.</remarks>
internal sealed record ThawWorldzoneTileBins(int Columns, int Rows, ReadOnlyMemory<uint> Words)
{
    internal const int TileSize = 8;

    internal static ThawWorldzoneTileBins Build(int width, int height,
        IReadOnlyList<ThawWorldzoneGpuTriangle> triangles, ThawWorldzoneGpuFrameStorage? storage = null,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(triangles);
        token.ThrowIfCancellationRequested();

        var columns = (width - 1) / TileSize + 1;
        var rows = (height - 1) / TileSize + 1;
        var maximumWords = Array.MaxLength / sizeof(uint);
        var headerLength = (long)columns * rows * 2;
        if (headerLength > maximumWords)
        {
            throw new InvalidDataException("WorldZone viewport exceeds the tile header capacity.");
        }

        var tileCount = (int)headerLength / 2;
        Span<int> counts = storage is null ? new int[tileCount] : storage.ResetCursors(tileCount);
        var totalLength = headerLength;
        foreach (var triangle in triangles)
        {
            token.ThrowIfCancellationRequested();
            if (triangle.MinX < 0 || triangle.MinY < 0 || triangle.MaxX >= width || triangle.MaxY >= height ||
                triangle.MaxX < triangle.MinX || triangle.MaxY < triangle.MinY)
            {
                throw new InvalidDataException("A WorldZone triangle has invalid viewport bounds.");
            }

            var coverage = new ThawWorldzoneTileCoverage(triangle);
            for (var y = coverage.FirstRow; y <= coverage.LastRow; y++)
            {
                token.ThrowIfCancellationRequested();
                if (!coverage.TryGetColumns(y, out var x0, out var x1))
                {
                    continue;
                }
                totalLength += x1 - x0 + 1;
                if (totalLength > maximumWords)
                {
                    throw new InvalidDataException("WorldZone triangle references exceed the tile buffer capacity.");
                }

                var row = y * columns;
                for (var x = x0; x <= x1; x++)
                {
                    counts[row + x]++;
                }
            }
        }

        var tileWords = storage?.ReserveTileWords((int)totalLength, maximumWords) ?? new uint[(int)totalLength];
        var words = tileWords.Span;
        var cursor = (int)headerLength;
        for (var tile = 0; tile < counts.Length; tile++)
        {
            if ((tile & 4095) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            words[2 * tile] = (uint)cursor;
            words[2 * tile + 1] = (uint)counts[tile];
            (counts[tile], cursor) = (cursor, cursor + counts[tile]);
        }

        // Reuse the count array as fill cursors. Visiting triangles in order makes each list stable.
        for (var index = 0; index < triangles.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var coverage = new ThawWorldzoneTileCoverage(triangles[index]);
            for (var y = coverage.FirstRow; y <= coverage.LastRow; y++)
            {
                token.ThrowIfCancellationRequested();
                if (!coverage.TryGetColumns(y, out var x0, out var x1))
                {
                    continue;
                }
                var row = y * columns;
                for (var x = x0; x <= x1; x++)
                {
                    words[counts[row + x]++] = (uint)index;
                }
            }
        }

        return new ThawWorldzoneTileBins(columns, rows, tileWords);
    }
}
