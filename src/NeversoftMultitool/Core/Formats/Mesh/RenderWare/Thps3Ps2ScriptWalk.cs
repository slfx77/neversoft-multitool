// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     Follows a THPS3 script through the scripts that it calls, as it runs in free skate: one player and no goal done. A branch
///     under any other condition is not taken, nor is the one after its else.
/// </summary>
internal static class Thps3Ps2ScriptWalk
{
    private const int DeepestCall = 16;

    private static readonly Dictionary<uint, bool> Decided = new()
    {
        [QbChecksum.HashLower("IsCareerMode")] = false,
        [QbChecksum.HashLower("InMultiplayerGame")] = false,
        [QbChecksum.HashLower("InNetGame")] = false,
        [QbChecksum.HashLower("InSplitScreenGame")] = false,
        [QbChecksum.HashLower("GetGoal")] = false
    };

    /// <summary>What to do after a line.</summary>
    internal enum Step
    {
        /// <summary>Run the script that the line calls, if it calls one, then go on.</summary>
        Follow,

        /// <summary>Go on with the next line.</summary>
        Next,

        /// <summary>End the walk.</summary>
        Stop
    }

    private enum Branch
    {
        Taken,
        NotTaken,
        Undecided,
        Done
    }

    /// <summary>Looks at a line that runs. Its first token is a name.</summary>
    /// <param name="line">The line.</param>
    internal delegate Step Visit(ReadOnlySpan<QbToken> line);

    /// <summary>Runs a script.</summary>
    /// <param name="level">The level's own script, beside its scene.</param>
    /// <param name="scripts">The global scripts the game loads.</param>
    /// <param name="start">The script to run.</param>
    /// <param name="visit">Looks at each line that runs.</param>
    /// <param name="token">Cancels the reading.</param>
    internal static void Walk(Thps3ProQb level, IReadOnlyList<Thps3ProQb> scripts, uint start, Visit visit,
        CancellationToken token)
    {
        var calling = new HashSet<uint>();
        var stopped = false;
        Run(start);

        void Run(uint name)
        {
            token.ThrowIfCancellationRequested();
            if (calling.Count >= DeepestCall || calling.Contains(name) || Find(level, scripts, name) is not var (source, body))
            {
                return;
            }

            calling.Add(name);
            var branches = new Stack<Branch>();
            foreach (var line in source.Lines(body).Lines)
            {
                var tokens = line.Span;
                switch (tokens[0].Type)
                {
                    case QbTokenType.KeywordIf:
                        branches.Push(Decide(tokens[1..]));
                        continue;
                    case QbTokenType.KeywordElseIf when branches.Count > 0:
                        branches.Push(branches.Pop() switch
                        {
                            Branch.NotTaken => Decide(tokens[1..]),
                            Branch.Taken or Branch.Done => Branch.Done,
                            _ => Branch.Undecided
                        });
                        continue;
                    case QbTokenType.KeywordElse when branches.Count > 0:
                        branches.Push(branches.Pop() switch
                        {
                            Branch.NotTaken => Branch.Taken,
                            Branch.Taken or Branch.Done => Branch.Done,
                            _ => Branch.Undecided
                        });
                        continue;
                    case QbTokenType.KeywordEndIf or QbTokenType.KeywordEndSwitch when branches.Count > 0:
                        branches.Pop();
                        continue;
                    case QbTokenType.KeywordSwitch:
                        branches.Push(Branch.Undecided);
                        continue;
                }

                if (branches.Any(static branch => branch != Branch.Taken))
                {
                    continue;
                }

                if (tokens[0].Type == QbTokenType.KeywordReturn)
                {
                    break;
                }

                if (tokens[0].Type != QbTokenType.Name)
                {
                    continue;
                }

                var step = visit(tokens);
                if (step == Step.Follow)
                {
                    Run(tokens[0].NameChecksum);
                }

                stopped |= step == Step.Stop;
                if (stopped)
                {
                    break;
                }
            }

            calling.Remove(name);
        }
    }

    private static Branch Decide(ReadOnlySpan<QbToken> condition)
    {
        var negated = condition is [{ Type: QbTokenType.KeywordNot }, ..];
        if (negated)
        {
            condition = condition[1..];
        }

        if (condition is not [{ Type: QbTokenType.Name } predicate, ..] || !Decided.TryGetValue(predicate.NameChecksum, out var value))
        {
            return Branch.Undecided;
        }

        return value != negated ? Branch.Taken : Branch.NotTaken;
    }

    // The level's script first. A function the global scripts define more than once is not followed.
    private static (Thps3ProQb Source, ReadOnlyMemory<QbToken> Body)? Find(Thps3ProQb level, IReadOnlyList<Thps3ProQb> scripts,
        uint name)
    {
        try
        {
            if (level.Function(name) is { } own)
            {
                return (level, own);
            }

            (Thps3ProQb, ReadOnlyMemory<QbToken>)? found = null;
            foreach (var script in scripts)
            {
                if (script.Function(name) is { } body)
                {
                    if (found is not null)
                    {
                        return null;
                    }

                    found = (script, body);
                }
            }

            return found;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
