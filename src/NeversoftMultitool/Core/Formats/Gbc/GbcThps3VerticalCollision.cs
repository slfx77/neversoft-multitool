namespace NeversoftMultitool.Core.Formats.Gbc;

public sealed partial class GbcThps3Collision
{
    public const string VerticalScope =
        "Original 002:6619 search over the immutable initial collision map. Bounded lookup/mask operations preserve wrapped coordinates, sticky flags and early returns; no movement, dynamic map, curve or object physics is executed";

    public const string VerticalCoordinatePolicy =
        "Input world BC/DE are reduced by 64 with 16-bit wrap, then y is aligned down to eight. BC always returns local x. Only normal returns restore 64 to y; the initial larger-class return keeps local y";

    /// <summary>
    ///     Original 002:6619. A failed bound or cancellation returns no partial
    ///     result; a search that never finds a surface is not assigned a floor.
    /// </summary>
    public VerticalResult SearchVertical(int levelIndex, ushort worldX, ushort worldY,
        byte activePlaneD7D0, ushort heightReductionD812, int maximumSteps = 512,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (maximumSteps is < 1 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumSteps));
        }

        var x = unchecked((ushort)(worldX - 64));
        var y = (ushort)(unchecked((ushort)(worldY - 64)) & 0xFFF8);
        SearchFlags flags = default;
        var steps = new List<VerticalStep>();
        ushort rawWord;
        var value = QueryNext();
        flags = flags with { D7CE = flags.D7CD };
        if (value == 1)
        {
            while (value == 1)
            {
                y = unchecked((ushort)(y - 8));
                value = QueryNext();
            }

            if (value == 0)
            {
                y = unchecked((ushort)(y + 8));
                value = 1;
            }
        }
        else if (value == 0)
        {
            while (value == 0)
            {
                y = unchecked((ushort)(y + 8));
                value = QueryNext();
            }
        }

        if (value >= 0x10)
        {
            // CP 10 / RET NC: the earlier native query's HL remains intact.
            return Finish(false, (byte)(0x40 | (value == 0x10 ? 0x80 : 0)));
        }

        while (true)
        {
            if (value is 1 or 9)
            {
                return Finish(true, 0x80);
            }

            ReserveStep();
            var column = TestColumn(value, x, y, token);
            steps.Add(new VerticalStep(steps.Count, Column: column));
            y = column.DE;
            if (column.Hit)
            {
                return Finish(true, 0);
            }

            value = QueryNext();
            // Original 668C jumps to 6676, bypassing the >=10 early return.
            // A later large class therefore enters its native mask directly.
        }

        byte QueryNext()
        {
            ReserveStep();
            var query = Query(levelIndex, x, y, heightReductionD812, token);
            rawWord = query.HL;
            var classified = Classify(rawWord, activePlaneD7D0, flags);
            steps.Add(new VerticalStep(steps.Count, query, classified, flags));
            flags = classified.Flags;
            return classified.A;
        }

        void ReserveStep()
        {
            token.ThrowIfCancellationRequested();
            if (steps.Count >= maximumSteps)
            {
                throw new InvalidDataException("THPS3 vertical collision search exceeds its lookup/mask budget");
            }
        }

        VerticalResult Finish(bool normal, byte zeroAndSubtract)
        {
            token.ThrowIfCancellationRequested();
            var outputY = normal ? unchecked((ushort)(y + 64)) : y;
            // Normal ADD HL,DE preserves Z and replaces N/H/C.
            var cpuFlags = zeroAndSubtract;
            if (normal)
            {
                var halfCarry = (y & 4095) + 64 > 4095 ? 0x20 : 0;
                var carry = y + 64 > 65535 ? 0x10 : 0;
                cpuFlags = (byte)((zeroAndSubtract & 0x80) | halfCarry | carry);
            }
            return new VerticalResult(levelIndex, worldX, worldY, activePlaneD7D0, heightReductionD812, maximumSteps,
                value, cpuFlags, x, outputY, normal ? outputY : rawWord, flags, normal, steps.AsReadOnly());
        }
    }

    public sealed record VerticalStep(
        int Index,
        QueryResult? Query = null,
        Classification? Classification = null,
        SearchFlags? BeforeFlags = null,
        ColumnResult? Column = null);

    public sealed record VerticalResult(
        int LevelIndex,
        ushort WorldX,
        ushort WorldY,
        byte ActivePlaneD7D0,
        ushort HeightReductionD812,
        int MaximumSteps,
        byte A,
        byte F,
        ushort BC,
        ushort DE,
        ushort HL,
        SearchFlags Flags,
        bool RestoredWorldYOffset,
        IReadOnlyList<VerticalStep> Steps);
}
