// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Direct initial LevelObject placements in the selected Project 8 zone's sectioned node QB.</summary>
internal static class PspProject8LevelNodes
{
    private static readonly uint Name = Key.HashLower("Name");
    private static readonly uint Pos = Key.HashLower("Pos");
    private static readonly uint Angles = Key.HashLower("Angles");
    private static readonly uint Class = Key.HashLower("Class");
    private static readonly uint Type = Key.HashLower("Type");
    private static readonly uint Collision = Key.HashLower("CollisionMode");
    private static readonly uint Created = Key.HashLower("CreatedAtStart");
    private static readonly uint LevelObject = Key.HashLower("LevelObject");
    private static readonly uint Normal = Key.HashLower("Normal");
    private static readonly uint Geometry = Key.HashLower("Geometry");
    private static readonly uint Suspend = Key.HashLower("SuspendDistance");
    private static readonly uint Lod1 = Key.HashLower("lod_dist1");
    private static readonly uint Lod2 = Key.HashLower("lod_dist2");

    internal static IReadOnlyDictionary<uint, PspRemixLevelNodes.Placement> Read(
        byte[] nodeQb, string levelStem, CancellationToken token = default)
    {
        using var stream = new MemoryStream(nodeQb, writable: false);
        return Read(stream, levelStem, token);
    }

    /// <summary>Reads the remaining seekable member while the caller holds its package and cursor open.</summary>
    internal static IReadOnlyDictionary<uint, PspRemixLevelNodes.Placement> Read(
        Stream nodeQb, string levelStem, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var result = new Dictionary<uint, PspRemixLevelNodes.Placement>();
        if (!PspLevelCompositionManifest.HasSectionedEnvelope(nodeQb, token)) return result;

        var qb = QbFile.Parse(nodeQb, levelStem + ".qb.psp", token);
        var key = Key.HashLower(levelStem + "_NodeArray");
        var arrays = qb.Items.Where(item => item.NameChecksum == key).Take(2).ToArray();
        if (arrays is not [{ Kind: QbItemKind.Global } array]) return result;

        var tokens = qb.Tokens;
        var start = array.StartTokenIndex;
        var end = array.EndTokenIndex - 2; // The section parser terminates each global with an EndOfLine.
        if (end < start + 3 || tokens[start + 1].Type != T.Equals ||
            tokens[start + 2].Type != T.StartArray || tokens[end].Type != T.EndArray) return result;

        var seen = new HashSet<uint>();
        var fields = new Dictionary<uint, QbToken?>();
        for (var i = start + 3; i < end;)
        {
            token.ThrowIfCancellationRequested();
            if (tokens[i].Type != T.StartStruct)
                throw new InvalidDataException("Project 8 node array contains a non-struct element.");
            var next = PastValue(tokens, i, end);
            fields.Clear();
            if (ReadFields(tokens, i + 1, next - 1, fields, seen, result) &&
                TryInitialPlacement(fields, out var id, out var position))
            {
                var sourceName = qb.LocalNames.TryGetValue(id, out var text) && Key.HashLower(text) == id ? text : null;
                result.Add(id, new PspRemixLevelNodes.Placement(sourceName, position, Vector3.Zero));
            }
            i = next;
        }
        return result;
    }

    private static bool ReadFields(List<QbToken> tokens, int i, int end, Dictionary<uint, QbToken?> fields,
        HashSet<uint> seen, Dictionary<uint, PspRemixLevelNodes.Placement> result)
    {
        var valid = true;
        while (i < end)
        {
            var field = tokens[i++];
            if (field.Type != T.Name)
            {
                valid = false;
                i = PastValue(tokens, i - 1, end);
                continue;
            }
            QbToken? value = null;
            if (i < end && tokens[i].Type == T.Equals)
            {
                if (++i >= end) return false;
                value = tokens[i];
                i = PastValue(tokens, i, end);
            }
            // A name in any other top-level node makes this join ambiguous, including
            // nodes with templates or classes whose geometry we do not display.
            if (field.NameChecksum == Name && value is { Type: T.Name } && !seen.Add(value.NameChecksum))
            {
                result.Remove(value.NameChecksum);
                valid = false;
            }
            if (!fields.TryAdd(field.NameChecksum, value)) valid = false;
        }
        return valid;
    }

    private static bool TryInitialPlacement(Dictionary<uint, QbToken?> fields, out uint id, out Vector3 position)
    {
        id = 0;
        position = default;
        if (fields.GetValueOrDefault(Name) is not { Type: T.Name, NameChecksum: not 0 } name ||
            fields.GetValueOrDefault(Pos) is not { Type: T.Vector } p ||
            fields.GetValueOrDefault(Angles) is not { Type: T.Vector, FloatX: 0, FloatY: 0, FloatZ: 0 } ||
            !KeyEquals(fields, Class, LevelObject) || !KeyEquals(fields, Type, Normal) ||
            !KeyEquals(fields, Collision, Geometry) || !fields.TryGetValue(Created, out var flag) || flag != null)
            return false;

        foreach (var (key, value) in fields)
        {
            if (key == Name || key == Pos || key == Angles || key == Class || key == Type || key == Collision ||
                key == Created) continue;
            // Marseilles' other direct members are distance controls. Do not evaluate templates,
            // mode flags, scripts or another initialization component as unconditional startup.
            if ((key != Suspend && key != Lod1 && key != Lod2) || value is not { Type: T.Integer, IntValue: >= 0 })
                return false;
        }
        id = name.NameChecksum;
        position = new Vector3(p.FloatX, p.FloatY, p.FloatZ);
        return float.IsFinite(p.FloatX) && float.IsFinite(p.FloatY) && float.IsFinite(p.FloatZ);
    }

    private static bool KeyEquals(Dictionary<uint, QbToken?> fields, uint key, uint expected) =>
        fields.GetValueOrDefault(key) is { Type: T.Name } value && value.NameChecksum == expected;

    // The section reader validates container nesting. Skip complete child values to keep their
    // names, flags, and transforms outside the direct node's member set.
    private static int PastValue(List<QbToken> tokens, int index, int limit)
    {
        var depth = 0;
        do
        {
            var type = tokens[index++].Type;
            if (type == T.KeywordScript)
            {
                while (index < limit && tokens[index].Type != T.KeywordEndScript) index++;
                if (index == limit) break;
                index++;
            }
            else if (type is T.StartArray or T.StartStruct) depth++;
            else if (type is T.EndArray or T.EndStruct) depth--;
            if (depth == 0) return index;
        } while (index < limit);
        throw new InvalidDataException("Unterminated Project 8 node value.");
    }
}
