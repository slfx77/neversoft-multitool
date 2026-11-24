using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Startup placement of ordinary LevelObjects from a Remix park's own legacy NodeArray QB.</summary>
internal static class PspRemixLevelNodes
{
    private static readonly uint Name = Key.HashLower("name");
    private static readonly uint Pos = Key.HashLower("pos");
    private static readonly uint Angles = Key.HashLower("angles");
    private static readonly uint Class = Key.HashLower("class");
    private static readonly uint Type = Key.HashLower("type");
    private static readonly uint LevelObject = Key.HashLower("levelobject");
    private static readonly uint Normal = Key.HashLower("normal");
    private static readonly uint Collision = Key.HashLower("collisionmode");
    private static readonly uint Geometry = Key.HashLower("geometry");
    private static readonly uint Created = Key.HashLower("createdatstart");
    private static readonly uint AbsentInNet = Key.HashLower("absentinnetgames");
    private static readonly uint Suspend = Key.HashLower("suspenddistance");
    private static readonly uint Lod1 = Key.HashLower("lod_dist1");
    private static readonly uint Lod2 = Key.HashLower("lod_dist2");

    internal sealed record Placement(string? SourceName, Vector3 Position, Vector3 AnglesRadians)
    {
        // The Remix motion component restores the three source Euler angles in this order.
        internal Matrix4x4 LocalToWorld => Matrix4x4.CreateRotationX(AnglesRadians.X)
            * Matrix4x4.CreateRotationY(AnglesRadians.Y) * Matrix4x4.CreateRotationZ(AnglesRadians.Z)
            * Matrix4x4.CreateTranslation(Position);
    }

    internal static IReadOnlyDictionary<uint, Placement> Read(
        byte[] nodeQb, string levelStem, bool network, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var qb = QbFile.ParseLegacyFastBranches(nodeQb, levelStem + ".qb");
        var tokens = qb.Tokens.Where(t => t.Type is not (T.EndOfLine or T.EndOfLineNumber)).ToArray();
        var globals = new Dictionary<uint, Block>();
        if (tokens.Length == 0 || tokens[^1].Type != T.EndOfFile || !CollectGlobals(tokens, globals, token) ||
            !globals.TryGetValue(Key.HashLower(levelStem + "_NodeArray"), out var array) ||
            !array.IsDefined || tokens[array.Start].Type != T.StartArray) return new Dictionary<uint, Placement>();

        var found = new Dictionary<uint, Placement>();
        var allNames = new HashSet<uint>();
        for (var i = array.Start + 1; i < array.End; i++)
        {
            token.ThrowIfCancellationRequested();
            if (tokens[i].Type != T.StartStruct || !TryEnd(tokens, i, array.End, out var end))
                return new Dictionary<uint, Placement>();
            ReadNode(tokens, new Block(i, end), globals, qb.LocalNames, network, found, allNames);
            i = end;
        }
        return found;
    }

    // Legacy tr.qb emits a newline between '=' and '['. QbFile.Items ends that
    // assignment at the newline; the balanced token extent retains the whole array.
    private static bool CollectGlobals(QbToken[] tokens, Dictionary<uint, Block> globals, CancellationToken token)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (tokens[i].Type == T.KeywordScript)
            {
                while (++i < tokens.Length && tokens[i].Type != T.KeywordEndScript) { }
                if (i == tokens.Length) return false;
                continue;
            }
            if (tokens[i].Type is not (T.StartStruct or T.StartArray)) continue;
            if (!TryEnd(tokens, i, tokens.Length, out var end)) return false;
            if (i >= 2 && tokens[i - 2].Type == T.Name && tokens[i - 1].Type == T.Equals)
            {
                var key = tokens[i - 2].NameChecksum;
                if (!globals.TryAdd(key, new Block(i, end))) globals[key] = default;
            }
            i = end;
        }
        return true;
    }

    private static void ReadNode(QbToken[] tokens, Block node, Dictionary<uint, Block> globals,
        IReadOnlyDictionary<uint, string> localNames, bool network, Dictionary<uint, Placement> found, HashSet<uint> allNames)
    {
        uint? name = null;
        Block? template = null;
        Vector3? position = null, angles = null;
        var admitted = true;
        for (var i = node.Start + 1; i < node.End; i++)
        {
            var key = tokens[i];
            if (key.Type is T.StartStruct or T.StartArray)
            {
                admitted = false;
                if (!TryEnd(tokens, i, node.End, out i)) return;
                continue;
            }
            if (key.Type != T.Name) { admitted = false; continue; }
            if (i + 2 >= node.End || tokens[i + 1].Type != T.Equals)
            {
                if (template is not null || !globals.TryGetValue(key.NameChecksum, out var parent) ||
                    !parent.IsDefined || tokens[parent.Start].Type != T.StartStruct) admitted = false;
                else template = parent;
                continue;
            }

            i += 2;
            var value = tokens[i];
            if (value.Type is T.StartStruct or T.StartArray)
            {
                admitted = false;
                if (!TryEnd(tokens, i, node.End, out i)) return;
            }
            else if (key.NameChecksum == Name && value.Type == T.Name)
            {
                // Even a non-LevelObject or unsupported declaration makes a repeated join ambiguous.
                if (!allNames.Add(value.NameChecksum))
                {
                    found.Remove(value.NameChecksum);
                    admitted = false;
                }
                if (name.HasValue) admitted = false;
                name = value.NameChecksum;
            }
            else if (key.NameChecksum == Pos && position is null && TryVector(value, out var pos)) position = pos;
            else if (key.NameChecksum == Angles && angles is null && TryVector(value, out var rot)) angles = rot;
            else admitted = false;
        }
        if (admitted && name is { } id && template is { } block && position is { } p && angles is { } r &&
            StartsInMode(tokens, block, network))
        {
            var sourceName = localNames.TryGetValue(id, out var text) && !string.IsNullOrWhiteSpace(text) &&
                             Key.HashLower(text) == id ? text : null;
            found.Add(id, new Placement(sourceName, p, r));
        }
    }

    // The two observed ordinary Training templates contain only these members.
    // A conditional, second base, or another initialization component requires its own evaluation.
    private static bool StartsInMode(QbToken[] tokens, Block block, bool network)
    {
        var seen = new HashSet<uint>();
        for (var i = block.Start + 1; i < block.End; i++)
        {
            var key = tokens[i];
            if (key.Type != T.Name || !seen.Add(key.NameChecksum)) return false;
            var id = key.NameChecksum;
            if (id == Created || id == AbsentInNet) continue;
            if (i + 2 >= block.End || tokens[i + 1].Type != T.Equals) return false;
            var value = tokens[i += 2];
            if (id == Class || id == Type || id == Collision)
            {
                var expected = id == Class ? LevelObject : id == Type ? Normal : Geometry;
                if (value.Type != T.Name || value.NameChecksum != expected) return false;
            }
            else if (id == Lod1 || id == Lod2 || id == Suspend)
            {
                if (value.Type != T.Integer || id == Suspend && value.IntValue != 0) return false;
            }
            else return false;
        }
        return seen.Contains(Class) && seen.Contains(Type) && seen.Contains(Collision) &&
               seen.Contains(Created) && (!network || !seen.Contains(AbsentInNet));
    }

    private static bool TryVector(QbToken token, out Vector3 value)
    {
        value = new Vector3(token.FloatX, token.FloatY, token.FloatZ);
        return token.Type == T.Vector && float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private readonly record struct Block(int Start, int End)
    {
        internal bool IsDefined => End > Start;
    }

    private static bool TryEnd(QbToken[] tokens, int start, int limit, out int end)
    {
        end = -1;
        Span<T> closing = stackalloc T[64];
        var depth = 0;
        for (var i = start; i < limit; i++)
        {
            var type = tokens[i].Type;
            if (type is T.StartStruct or T.StartArray)
            {
                if (depth == closing.Length) return false;
                closing[depth++] = type == T.StartArray ? T.EndArray : T.EndStruct;
            }
            else if (type is T.EndStruct or T.EndArray)
            {
                if (depth == 0 || type != closing[--depth]) return false;
                if (depth != 0) continue;
                end = i;
                return true;
            }
        }
        return false;
    }
}
