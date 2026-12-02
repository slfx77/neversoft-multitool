// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Enumerates body clips from the understood literal clauses of one named SkateshopAI arm.</summary>
internal static class Thps4PcShopClips
{
    internal static IReadOnlyList<Thps4PcShopIdle.Choice> Read(ReadOnlySpan<QbToken> arm, bool flipped,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var clips = new List<Thps4PcShopIdle.Choice>();
        var seen = new HashSet<uint>();
        var streamSuffix = HasStreamSuffix(arm) ? arm[^4].Offset : (long?)null;
        if (streamSuffix.HasValue)
        {
            arm = arm[..^4];
        }
        if (arm.IsEmpty)
        {
            return [];
        }

        if (arm[0].Type != QbTokenType.KeywordRandom)
        {
            return ReadClause(arm, flipped, clips, seen, token) ? clips.AsReadOnly() : [];
        }

        if (streamSuffix is not { } suffix || RandomClauseStarts(arm, token) is not { } starts)
        {
            return [];
        }

        // The nonfinal alternatives jump to the common stream command. The last
        // falls through to it. Its preceding source newline is absent from the token view.
        var finalNameEnd = arm[^1].Offset + 5;
        var commonTarget = (long?)null;
        for (var i = 0; i + 1 < starts.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var clause = arm[starts[i]..starts[i + 1]];
            if (i + 2 < starts.Length)
            {
                var jump = clause[^1];
                var target = jump.Offset + 5 + jump.JumpOffset;
                if (jump.Type != QbTokenType.Jump || target < finalNameEnd || target > suffix ||
                    commonTarget.HasValue && target != commonTarget.Value)
                {
                    return [];
                }
                commonTarget = target;
                clause = clause[..^1];
            }
            if (!ReadClause(clause, flipped, clips, seen, token))
            {
                return [];
            }
        }

        return clips.AsReadOnly();
    }

    private static bool HasStreamSuffix(ReadOnlySpan<QbToken> arm) =>
        arm.Length >= 4 && Thps3ProQb.Named(arm[^4], "stream_freq") && arm[^3].Type == QbTokenType.Equals &&
        arm[^2].Type == QbTokenType.KeywordRandomRange && arm[^1].Type == QbTokenType.Pair;

    private static int[]? RandomClauseStarts(ReadOnlySpan<QbToken> arm, CancellationToken token)
    {
        var random = arm[0];
        if (random.RandomItems is not { Length: >= 2 } items || items.Length >= arm.Length)
        {
            return null;
        }
        var starts = new int[items.Length + 1];
        var position = 1;
        for (var i = 0; i < items.Length; i++, position++)
        {
            token.ThrowIfCancellationRequested();
            // THPS4's unweighted table uses the end of each displacement word as its origin.
            var offset = random.Offset + 5 + 4L * (i + 1) + items[i].JumpOffset;
            while (position < arm.Length && arm[position].Offset < offset)
            {
                position++;
            }
            if (position == arm.Length || arm[position].Offset != offset || i == 0 && position != 1)
            {
                return null;
            }
            starts[i] = position;
        }
        starts[^1] = arm.Length;
        return starts;
    }

    private static bool ReadClause(ReadOnlySpan<QbToken> clause, bool flipped, List<Thps4PcShopIdle.Choice> clips,
        HashSet<uint> seen, CancellationToken token)
    {
        if (clause.IsEmpty)
        {
            return false;
        }
        var i = 0;
        while (i < clause.Length)
        {
            token.ThrowIfCancellationRequested();
            // Other commands may change actors, props or local stance. This route
            // only admits literal calls with the profile's verified inherited stance.
            if (i + 3 >= clause.Length || !Thps3ProQb.Named(clause[i], "PlayAnim") ||
                !Thps3ProQb.Assigns(clause, i + 1, "Anim", QbTokenType.Name))
            {
                return false;
            }
            var key = clause[i + 3].NameChecksum;
            if (seen.Add(key))
            {
                clips.Add(new Thps4PcShopIdle.Choice(key, flipped));
            }
            i += 4;
            if (i == clause.Length)
            {
                return true;
            }
            if (!Thps3ProQb.Named(clause[i], "WaitAnimFinished"))
            {
                return false;
            }
            i++;
        }
        return true;
    }
}
