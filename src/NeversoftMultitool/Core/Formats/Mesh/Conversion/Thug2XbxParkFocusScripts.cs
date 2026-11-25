// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads only local literal node/template joins and a single unconditional water-kill call.</summary>
internal static class Thug2XbxParkFocusScripts
{
    private static readonly uint Name = Key.HashLower("Name");
    private static readonly uint Class = Key.HashLower("Class");
    private static readonly uint Trigger = Key.HashLower("TriggerScript");
    private static readonly uint Geometry = Key.HashLower("LevelGeometry");
    private static readonly uint Created = Key.HashLower("CreatedAtStart");
    private static readonly uint Water = Key.HashLower("Sk3_Killskater_Water");
    private static readonly uint NodeName = Key.HashLower("nodename");

    /// <summary>Interprets borrowed bytes; unsupported proof returns null or an empty exclusion set.</summary>
    /// <param name="data">The complete local legacy QB.</param>
    /// <param name="stem">The exact NodeArray prefix.</param>
    /// <param name="token">Cancels between declarations and bounded template expansions.</param>
    /// <returns>Authored sector checksums, never display-name or geometry-size matches.</returns>
    /// <exception cref="OperationCanceledException">Interpretation was canceled.</exception>
    internal static HashSet<uint>? Read(byte[] data, string stem, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        QbFile qb;
        try
        {
            qb = QbFile.ParseLegacyFastBranches(data, stem + ".qb");
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException
            or IndexOutOfRangeException or EndOfStreamException)
        {
            return null;
        }
        token.ThrowIfCancellationRequested();
        var tokens = qb.Tokens.Where(static value => value.Type is not (T.EndOfLine or T.EndOfLineNumber)).ToArray();
        if (tokens.Length == 0 || tokens[^1].Type != T.EndOfFile || tokens[^1].Offset != data.Length - 1)
        {
            return null;
        }
        var globals = new Dictionary<uint, Block>();
        var scripts = new Dictionary<uint, bool>();
        var symbols = new HashSet<uint>();
        for (var index = 0; index < tokens.Length - 1; index++)
        {
            token.ThrowIfCancellationRequested();
            if (tokens[index].Type == T.ChecksumName)
            {
                continue;
            }
            if (tokens[index].Type == T.KeywordScript)
            {
                var start = index;
                if (++index >= tokens.Length || tokens[index].Type != T.Name || !symbols.Add(tokens[index].NameChecksum))
                {
                    return null;
                }
                var id = tokens[index].NameChecksum;
                while (++index < tokens.Length && tokens[index].Type != T.KeywordEndScript)
                {
                    token.ThrowIfCancellationRequested();
                    if (tokens[index].Type == T.KeywordScript)
                    {
                        return null;
                    }
                }
                if (index == tokens.Length)
                {
                    return null;
                }
                scripts.Add(id, index - start == 6 && tokens[start + 2].Type == T.Name
                    && tokens[start + 2].NameChecksum == Water && tokens[start + 3].Type == T.Name
                    && tokens[start + 3].NameChecksum == NodeName && tokens[start + 4].Type == T.Equals
                    && tokens[start + 5].Type == T.Name
                    && tokens[start + 1].Offset == tokens[start].Offset + 1
                    && tokens[start + 3].Offset == tokens[start + 2].Offset + 5
                    && tokens[start + 4].Offset == tokens[start + 3].Offset + 5
                    && tokens[start + 5].Offset == tokens[start + 4].Offset + 1
                    && ExactBytes(data, tokens, new Block(start, index)));
                continue;
            }
            if (index + 2 >= tokens.Length || tokens[index].Type != T.Name || tokens[index + 1].Type != T.Equals
                || !symbols.Add(tokens[index].NameChecksum))
            {
                return null;
            }
            var key = tokens[index].NameChecksum;
            var value = index + 2;
            if (!TryValueEnd(tokens, value, tokens.Length, out var end))
            {
                return null;
            }
            // The parser tolerates resynchronization. Such bytes must never become literal proof.
            if (!ExactBytes(data, tokens, new Block(index, value)))
            {
                return null;
            }
            globals.Add(key, new Block(value, end));
            index = end;
        }
        if (!globals.TryGetValue(Key.HashLower(stem + "_NodeArray"), out var array)
            || tokens[array.Start].Type != T.StartArray || !ExactBytes(data, tokens, array))
        {
            return null;
        }
        var names = new HashSet<uint>();
        var excluded = new HashSet<uint>();
        // Optional template interpretation is bounded independently of any recursively repeated DAG.
        var remainingTemplateTokens = 4L * tokens.Length;
        for (var index = array.Start + 1; index < array.End; index++)
        {
            token.ThrowIfCancellationRequested();
            if (tokens[index].Type != T.StartStruct || !TryValueEnd(tokens, index, array.End, out var end))
            {
                return null;
            }
            var node = new Block(index, end);
            var fields = new Dictionary<uint, uint>();
            var active = new HashSet<uint>();
            var valid = ReadFields(data, tokens, node, globals, fields, active, ref remainingTemplateTokens, token);
            if (remainingTemplateTokens < 0)
            {
                return null;
            }
            // Every node's direct name is checked, including unsupported and non-geometry nodes.
            // That prevents an unrelated declaration from making the checksum join ambiguous.
            if (!DirectName(tokens, node, out var name) || !names.Add(name))
            {
                return null;
            }
            if (valid && fields.GetValueOrDefault(Name) == name && fields.GetValueOrDefault(Class) == Geometry
                && fields.TryGetValue(Trigger, out var handler) && scripts.GetValueOrDefault(handler))
            {
                excluded.Add(name);
            }
            index = end;
        }
        token.ThrowIfCancellationRequested();
        return excluded;
    }

    /// <summary>Resolves local literal templates with unique relevant members and bounded acyclic inheritance.</summary>
    private static bool ReadFields(byte[] data, QbToken[] tokens, Block block, Dictionary<uint, Block> globals,
        Dictionary<uint, uint> fields, HashSet<uint> active, ref long remainingTemplateTokens, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        remainingTemplateTokens -= block.End - block.Start + 1;
        if (remainingTemplateTokens < 0 || active.Count >= 32 || !ExactBytes(data, tokens, block))
        {
            return false;
        }
        for (var index = block.Start + 1; index < block.End; index++)
        {
            token.ThrowIfCancellationRequested();
            var key = tokens[index];
            if (key.Type != T.Name)
            {
                return false;
            }
            if (index + 1 < block.End && tokens[index + 1].Type == T.Equals)
            {
                index += 2;
                if (index >= block.End || !TryValueEnd(tokens, index, block.End, out var end))
                {
                    return false;
                }
                if ((key.NameChecksum == Name || key.NameChecksum == Class || key.NameChecksum == Trigger)
                    && (tokens[index].Type != T.Name || !fields.TryAdd(key.NameChecksum, tokens[index].NameChecksum)))
                {
                    return false;
                }
                index = end;
            }
            else if (globals.TryGetValue(key.NameChecksum, out var template))
            {
                if (tokens[template.Start].Type != T.StartStruct || !active.Add(key.NameChecksum)
                    || !ReadFields(data, tokens, template, globals, fields, active, ref remainingTemplateTokens, token))
                {
                    return false;
                }
                active.Remove(key.NameChecksum);
            }
            else if (key.NameChecksum != Created)
            {
                // A global-dependent component could change Class or TriggerScript; do not interpret it.
                return false;
            }
        }
        return true;
    }

    /// <summary>Reads the unique direct literal name without depending on another node's template validity.</summary>
    private static bool DirectName(QbToken[] tokens, Block block, out uint name)
    {
        name = 0;
        var seen = false;
        for (var index = block.Start + 1; index < block.End; index++)
        {
            if (tokens[index].Type != T.Name)
            {
                return false;
            }
            if (index + 1 >= block.End || tokens[index + 1].Type != T.Equals)
            {
                continue;
            }
            var key = tokens[index].NameChecksum;
            index += 2;
            if (!TryValueEnd(tokens, index, block.End, out var end))
            {
                return false;
            }
            if (key == Name)
            {
                if (seen || tokens[index].Type != T.Name)
                {
                    return false;
                }
                name = tokens[index].NameChecksum;
                seen = true;
            }
            index = end;
        }
        return seen;
    }

    /// <summary>Finds one literal value, preserving balanced arrays/structs rather than newline-truncated QB item extents.</summary>
    private static bool TryValueEnd(QbToken[] tokens, int start, int limit, out int end)
    {
        end = start;
        if (start >= limit)
        {
            return false;
        }
        if (tokens[start].Type is not (T.StartStruct or T.StartArray))
        {
            return tokens[start].Type is T.Name or T.Integer or T.HexInteger or T.Float or T.String or T.LocalString
                or T.Vector or T.Pair;
        }
        Span<T> closing = stackalloc T[64];
        var depth = 0;
        for (var index = start; index < limit; index++)
        {
            var type = tokens[index].Type;
            if (type is T.StartStruct or T.StartArray)
            {
                if (depth == closing.Length)
                {
                    return false;
                }
                closing[depth++] = type == T.StartArray ? T.EndArray : T.EndStruct;
            }
            else if (type is T.EndStruct or T.EndArray)
            {
                if (depth == 0 || type != closing[--depth])
                {
                    return false;
                }
                if (depth == 0)
                {
                    end = index;
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Refuses omitted/resynchronized bytes inside the selected literal or single-call proof.</summary>
    private static bool ExactBytes(byte[] data, QbToken[] tokens, Block block)
    {
        var next = tokens[block.Start].Offset;
        for (var index = block.Start; index <= block.End; index++)
        {
            var item = tokens[index];
            while (next < item.Offset)
            {
                if (data[next] == (byte)T.EndOfLine)
                {
                    next++;
                }
                else if (data[next] == (byte)T.EndOfLineNumber && next + 5 <= item.Offset)
                {
                    next += 5;
                }
                else
                {
                    return false;
                }
            }
            if (next != item.Offset || next >= data.Length || data[next] != (byte)item.Type)
            {
                return false;
            }
            var size = item.Type switch
            {
                T.Name or T.Integer or T.HexInteger or T.Float => 5L,
                T.Vector => 13,
                T.Pair => 9,
                T.String or T.LocalString when next + 5 <= data.Length =>
                    5L + BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)next + 1, 4)),
                T.StartStruct or T.EndStruct or T.StartArray or T.EndArray or T.Equals or T.Comma
                    or T.KeywordScript or T.KeywordEndScript => 1,
                _ => 0
            };
            if (size == 0 || size > data.Length - next)
            {
                return false;
            }
            next += size;
        }
        return true;
    }

    private readonly record struct Block(int Start, int End);
}
