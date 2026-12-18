// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using Step = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3Ps2ScriptWalk.Step;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     What the script of the one-player restart creates and removes when a THPS3 level starts in free skate, by following it
///     through the global scripts it calls. Airport builds itself so: its restart calls CPF_AP_BeginAt_StartArea, which creates
///     every area by the beginning of its name, although no area's node says CreatedAtStart.
/// </summary>
internal static class Thps3Ps2LevelStart
{
    private static readonly uint Create = QbChecksum.HashLower("Create");
    private static readonly uint Kill = QbChecksum.HashLower("Kill");
    private static readonly uint Prefix = QbChecksum.HashLower("prefix");
    private static readonly uint Name = QbChecksum.HashLower("name");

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
        Thps3Ps2ScriptWalk.Walk(level, scripts, start, line =>
        {
            var command = line[0].NameChecksum;
            if (command != Create && command != Kill)
            {
                return Step.Follow;
            }

            if (Read(line) is { } change)
            {
                changes.Add(change with { Creates = command == Create });
            }

            return Step.Next;
        }, token);
        return changes;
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
