// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Replay;

/// <summary>Reads which joints move each corner of a compiled skin, and how much.</summary>
/// <remarks>
///     Rows of bytes stand before the corners of a batch. First come runs, the last corners first: three times how many corners,
///     then the slots of one to three matrices in the vertex unit's memory. A row without a slot ends them. Then come the matrices
///     to load: the slot, and three times the joint plus one. One more row follows. A slot keeps its matrix until a later batch
///     loads another. The names of a corner's two output slots hold its first two weights, in 32nds, in bits 10 to 14. What is
///     left belongs to the third joint. Every compiled skin of Underground 2, American Wasteland, Project 8 and Proving Ground
///     follows this.
/// </remarks>
internal sealed class ReplayJoints
{
    /// <summary>The bytes of one corner's row of texture coordinates and output slots.</summary>
    internal const int RowBytes = 8;

    private const int ByteRows = 2;
    private const int WeightShift = 10;
    private const uint WeightMask = 31;
    private const int WholeWeight = 32;

    private readonly Dictionary<uint, int> _slots = [];

    /// <summary>Reads one batch. The batches must come in the order of the file.</summary>
    /// <param name="writes">What the batch writes before its corners.</param>
    /// <param name="rows">The row of texture coordinates and output slots of every corner.</param>
    /// <returns>The joints of every corner, or an empty array when the batch does not follow the rule.</returns>
    internal ReplayInfluences[] Read(IEnumerable<ReplayContextWrite> writes, ReadOnlySpan<byte> rows)
    {
        Vu1Qword[] words = [.. writes.Where(static write => write.Unpack.Vl == ByteRows).SelectMany(static write => write.Words)];
        var runs = Array.FindIndex(words, static word => word.Y == 0);
        if (runs < 0)
        {
            return [];
        }

        foreach (var load in words.AsSpan(runs + 1, Math.Max(0, words.Length - runs - 2)))
        {
            if (load.Y % 3 != 1)
            {
                return [];
            }

            _slots[load.X] = (int)(load.Y / 3);
        }

        var corners = new ReplayInfluences[rows.Length / RowBytes];
        var next = corners.Length;
        foreach (var run in words.AsSpan(0, runs))
        {
            var count = (int)(run.X / 3);
            if (run.X % 3 != 0 || count > next || !_slots.TryGetValue(run.Y, out var first)
                || !TryJoint(run.Z, out var second) || !TryJoint(run.W, out var third))
            {
                return [];
            }

            next -= count;
            for (var corner = next; corner < next + count; corner++)
            {
                if (Weigh(first, second, third, rows[(corner * RowBytes)..]) is not { } influences)
                {
                    return [];
                }

                corners[corner] = influences;
            }
        }

        return next == 0 ? corners : [];
    }

    private static ReplayInfluences? Weigh(int first, int? second, int? third, ReadOnlySpan<byte> row)
    {
        var one = Weight(row[4..]);
        var two = Weight(row[6..]);
        return (second, third) switch
        {
            (null, null) when one + two == 0 => new ReplayInfluences(first, 0, 0, 1, 0, 0),
            ({ } other, null) when one + two == WholeWeight => new ReplayInfluences(first, other, 0, Share(one), Share(two), 0),
            ({ } other, { } last) when one + two is > 0 and < WholeWeight =>
                new ReplayInfluences(first, other, last, Share(one), Share(two), Share(WholeWeight - one - two)),
            _ => null
        };
    }

    private static int Weight(ReadOnlySpan<byte> name) =>
        (int)(BinaryPrimitives.ReadUInt16LittleEndian(name) >> WeightShift & WeightMask);

    private static float Share(int weight) => weight / (float)WholeWeight;

    private bool TryJoint(uint slot, out int? joint)
    {
        var isLoaded = _slots.TryGetValue(slot, out var found);
        joint = isLoaded ? found : null;
        return isLoaded || slot == 0;
    }
}

/// <summary>The joints that move a corner, and the share of each.</summary>
internal readonly record struct ReplayInfluences(int Joint0, int Joint1, int Joint2, float Weight0, float Weight1, float Weight2);
