// SPDX-License-Identifier: 0BSD
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     What a zone's own start script creates. The nodes of Santa Monica's roller coaster do not say CreatedAtStart; its script
///     Z_SM_InitializeLevel creates them when the level starts, as long as the story has not reached the Ferris wheel.
/// </summary>
internal static class ZoneStartScript
{
    private const int DeepestCall = 8;

    private static readonly uint Create = QbChecksum.HashLower("create");
    private static readonly uint Name = QbChecksum.HashLower("name");
    private static readonly uint StoryFlag = QbChecksum.HashLower("GetNodeFlag");

    // One player alone.
    private static readonly uint Multiplayer = QbChecksum.HashLower("InMultiplayerGame");

    /// <summary>Reads what a zone's start script creates.</summary>
    /// <param name="file">A script file of the zone.</param>
    /// <param name="zone">The zone's name, such as <c>z_sm</c>.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>
    ///     The checksums of the created nodes, each with the story state it waits for or 0. Nothing that depends on another
    ///     condition is in it. Empty when the file has no start script.
    /// </returns>
    internal static Dictionary<uint, uint> Read(QbFile file, string zone, CancellationToken token)
    {
        var created = new Dictionary<uint, uint>();
        Follow(QbChecksum.HashLower(zone + "_InitializeLevel"), 0, 0);
        return created;

        void Follow(uint script, uint state, int depth)
        {
            token.ThrowIfCancellationRequested();
            var item = file.Items.Find(item => item.Kind == QbItemKind.Script && item.NameChecksum == script);
            if (item is null || depth > DeepestCall)
            {
                return;
            }

            // Each open condition: the story state that must be on, 0 for one that holds, and null for one that is not known.
            var conditions = new Stack<uint?>();
            foreach (var line in Lines(file, item))
            {
                switch (line[0].Type)
                {
                    case T.KeywordIf:
                        conditions.Push(Condition(line[1..]));
                        continue;
                    case T.KeywordSwitch:
                        conditions.Push(null);
                        continue;
                    case T.KeywordElse or T.KeywordElseIf when conditions.Count > 0:
                        conditions.Pop();
                        conditions.Push(null);
                        continue;
                    case T.KeywordEndIf or T.KeywordEndSwitch when conditions.Count > 0:
                        conditions.Pop();
                        continue;
                }

                var states = conditions.Append(state).Where(static condition => condition != 0).Distinct().ToList();
                if (line[0].Type != T.Name || states.Contains(null) || states.Count > 1)
                {
                    continue;
                }

                var waits = states.Count == 0 ? 0 : states[0].GetValueOrDefault();
                if (line[0].NameChecksum != Create)
                {
                    Follow(line[0].NameChecksum, waits, depth + 1);
                }
                else if (line is [_, { Type: T.Name } field, { Type: T.Equals }, { Type: T.Name } node] && field.NameChecksum == Name)
                {
                    created.TryAdd(node.NameChecksum, waits);
                }
            }
        }
    }

    private static uint? Condition(ReadOnlySpan<QbToken> condition) => condition switch
    {
        [{ Type: T.Name } question, { Type: T.Name } flag] when question.NameChecksum == StoryFlag => flag.NameChecksum,
        [{ Type: T.KeywordNot }, { Type: T.Name } question] when question.NameChecksum == Multiplayer => 0,
        _ => null
    };

    // The lines without the braces that some versions put around the parameters of a command.
    private static List<QbToken[]> Lines(QbFile file, QbItem script)
    {
        var lines = new List<QbToken[]>();
        var line = new List<QbToken>();
        foreach (var word in CollectionsMarshal.AsSpan(file.Tokens)[script.StartTokenIndex..script.EndTokenIndex])
        {
            if (word.Type is T.EndOfLine or T.EndOfLineNumber)
            {
                if (line.Count > 0)
                {
                    lines.Add([.. line]);
                    line.Clear();
                }
            }
            else if (word.Type is not (T.StartStruct or T.EndStruct))
            {
                line.Add(word);
            }
        }

        return lines;
    }
}
