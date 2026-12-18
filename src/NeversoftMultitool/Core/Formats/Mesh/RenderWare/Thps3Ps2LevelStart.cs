// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     What the script of the one-player restart creates and removes when a THPS3 level starts in free skate, by following it
///     through the global scripts it calls. Airport builds itself so: its restart calls CPF_AP_BeginAt_StartArea, which creates
///     every area by the beginning of its name, although no area's node says CreatedAtStart.
/// </summary>
internal static class Thps3Ps2LevelStart
{
    private const int DeepestCall = 16;
    private static readonly uint Create = QbChecksum.HashLower("Create");
    private static readonly uint Kill = QbChecksum.HashLower("Kill");
    private static readonly uint Prefix = QbChecksum.HashLower("prefix");
    private static readonly uint Name = QbChecksum.HashLower("name");

    // Free skate, one player, no goal done. A branch under any other condition is not taken, nor is the one after its else.
    private static readonly Dictionary<uint, bool> Decided = new()
    {
        [QbChecksum.HashLower("IsCareerMode")] = false,
        [QbChecksum.HashLower("InMultiplayerGame")] = false,
        [QbChecksum.HashLower("InNetGame")] = false,
        [QbChecksum.HashLower("InSplitScreenGame")] = false,
        [QbChecksum.HashLower("GetGoal")] = false
    };

    private enum Branch
    {
        Taken,
        NotTaken,
        Undecided,
        Done
    }

    /// <summary>Runs a level's start script.</summary>
    /// <param name="level">The level's own script, beside its scene.</param>
    /// <param name="scripts">The global scripts the game loads.</param>
    /// <param name="start">The script that runs when the skater starts.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The creations and removals, in the order they happen.</returns>
    internal static IReadOnlyList<Change> Read(Thps3ProQb level, IReadOnlyList<Thps3ProQb> scripts, uint start,
        CancellationToken token)
    {
        var changes = new List<Change>();
        var calling = new HashSet<uint>();
        Run(start);
        return changes;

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

                var command = tokens[0].NameChecksum;
                if ((command == Create || command == Kill) && Read(tokens) is { } change)
                {
                    changes.Add(change with { Creates = command == Create });
                }
                else
                {
                    Run(command);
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

        return condition is [{ Type: QbTokenType.Name } predicate, ..] && Decided.TryGetValue(predicate.NameChecksum, out var value)
            ? value != negated ? Branch.Taken : Branch.NotTaken
            : Branch.Undecided;
    }

    // Create prefix = "StartArea", or Kill name = TRG_Looter_Car. A name chosen at random is not a change this can state.
    private static Change? Read(ReadOnlySpan<QbToken> line)
    {
        if (line is not [_, { Type: QbTokenType.Name } field, { Type: QbTokenType.Equals }, var value])
        {
            return null;
        }

        if (field.NameChecksum == Prefix && value is { Type: QbTokenType.String, StringValue: { Length: > 0 } prefix })
        {
            return new Change(true, null, prefix);
        }

        return field.NameChecksum == Name && value.Type == QbTokenType.Name ? new Change(true, value.NameChecksum, null) : null;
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

    /// <summary>One creation or removal.</summary>
    /// <param name="Creates">Whether it creates; otherwise it removes.</param>
    /// <param name="Name">The checksum of the one node's name, or null when it goes by the beginning of names.</param>
    /// <param name="Prefix">The beginning of the names, or null when it names one node.</param>
    internal readonly record struct Change(bool Creates, uint? Name, string? Prefix)
    {
        /// <summary>Whether it applies to a node.</summary>
        /// <param name="key">The checksum of the node's name.</param>
        /// <param name="text">The node's name.</param>
        internal bool Applies(uint key, string text) =>
            Name == key || (Prefix is { } prefix && text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
