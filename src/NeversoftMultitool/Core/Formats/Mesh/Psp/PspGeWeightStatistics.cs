namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Per-vertex PSP GE weight census. Declared width and positive cardinality
///     are intentionally separate: source lanes are sparse and a nonzero weight
///     can occur after several zero lanes.
/// </summary>
public readonly record struct PspGeWeightStatistics
{
    public int DeclaredWidth1 { get; init; }
    public int DeclaredWidth2 { get; init; }
    public int DeclaredWidth3 { get; init; }
    public int DeclaredWidth4 { get; init; }
    public int DeclaredWidth5 { get; init; }
    public int DeclaredWidth6 { get; init; }
    public int DeclaredWidth7 { get; init; }
    public int DeclaredWidth8 { get; init; }
    public int PositiveCount1 { get; init; }
    public int PositiveCount2 { get; init; }
    public int PositiveCount3 { get; init; }
    public int PositiveCount4 { get; init; }
    public int PositiveCount5 { get; init; }
    public int PositiveCount6 { get; init; }
    public int PositiveCount7 { get; init; }
    public int PositiveCount8 { get; init; }

    public int WideDeclaredVertexCount => checked(
        DeclaredWidth5 + DeclaredWidth6 + DeclaredWidth7 + DeclaredWidth8);

    /// <summary>
    ///     The widest weight count that any draw actually used, or zero when none did.
    /// </summary>
    public int MaxPositiveCount
    {
        get
        {
            int[] counts =
            [
                PositiveCount1, PositiveCount2, PositiveCount3, PositiveCount4,
                PositiveCount5, PositiveCount6, PositiveCount7, PositiveCount8
            ];

            for (var width = counts.Length; width > 0; width--)
            {
                if (counts[width - 1] > 0)
                {
                    return width;
                }
            }

            return 0;
        }
    }

    public int GetDeclaredWidthCount(int width)
    {
        return width switch
        {
            1 => DeclaredWidth1,
            2 => DeclaredWidth2,
            3 => DeclaredWidth3,
            4 => DeclaredWidth4,
            5 => DeclaredWidth5,
            6 => DeclaredWidth6,
            7 => DeclaredWidth7,
            8 => DeclaredWidth8,
            _ => throw new ArgumentOutOfRangeException(nameof(width))
        };
    }

    public int GetPositiveCount(int count)
    {
        return count switch
        {
            1 => PositiveCount1,
            2 => PositiveCount2,
            3 => PositiveCount3,
            4 => PositiveCount4,
            5 => PositiveCount5,
            6 => PositiveCount6,
            7 => PositiveCount7,
            8 => PositiveCount8,
            _ => throw new ArgumentOutOfRangeException(nameof(count))
        };
    }

    internal static PspGeWeightStatistics FromHistograms(
        ReadOnlySpan<int> declaredWidths,
        ReadOnlySpan<int> positiveCounts)
    {
        if (declaredWidths.Length != 8 || positiveCounts.Length != 8)
        {
            throw new ArgumentException("PSP weight histograms must contain eight buckets");
        }

        return new PspGeWeightStatistics
        {
            DeclaredWidth1 = declaredWidths[0],
            DeclaredWidth2 = declaredWidths[1],
            DeclaredWidth3 = declaredWidths[2],
            DeclaredWidth4 = declaredWidths[3],
            DeclaredWidth5 = declaredWidths[4],
            DeclaredWidth6 = declaredWidths[5],
            DeclaredWidth7 = declaredWidths[6],
            DeclaredWidth8 = declaredWidths[7],
            PositiveCount1 = positiveCounts[0],
            PositiveCount2 = positiveCounts[1],
            PositiveCount3 = positiveCounts[2],
            PositiveCount4 = positiveCounts[3],
            PositiveCount5 = positiveCounts[4],
            PositiveCount6 = positiveCounts[5],
            PositiveCount7 = positiveCounts[6],
            PositiveCount8 = positiveCounts[7]
        };
    }
}
