using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>The source-loaded PG action graph; every native table slot is retained.</summary>
public static class PgAnimationGraphFile
{
    public const int MaximumBytes = 2 * 1024 * 1024;
    private const int MaximumRecords = 8192;
    private const int MaximumElements = 131072;

    public static PgAnimationGraphData Parse(byte[] raw, PgBodyData body, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(body);
        token.ThrowIfCancellationRequested();
        if (raw.Length is < 14 or > MaximumBytes)
        {
            throw Invalid("Graph byte length exceeds its budget.");
        }

        var cursor = new Cursor(raw);
        var elements = 0;
        var clipIds = new int[Count(ref cursor, 1, ref elements)];
        for (var i = 0; i < clipIds.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            clipIds[i] = cursor.Byte();
            if (clipIds[i] >= body.ClipOffsets.Count)
            {
                throw Invalid("Graph clip ID has no rider binding.");
            }
        }

        var motion = new PgAnimationMotionKey[Count(ref cursor, 3, ref elements)];
        for (var i = 0; i < motion.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var offset = cursor.Offset;
            var phase = cursor.Word();
            var x = cursor.Short();
            var y = cursor.Short();
            motion[i] = new PgAnimationMotionKey(offset, cursor.Offset - offset, cursor.Hex(offset), i, phase, x, y);
        }

        var actions = new PgAnimationAction[Count(ref cursor, 14, ref elements)];
        for (var i = 0; i < actions.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var offset = cursor.Offset;
            var packed = cursor.Byte();
            var kind = packed & 15;
            var flags = packed & 240;
            var b = new int[8];
            var s = new[] { 0, -1 };
            var integers = new int[4];
            int[]? targetWords = null;
            b[0] = kind;
            b[1] = unchecked((sbyte)flags);
            if (kind is 4 or 5)
            {
                s[1] = cursor.Short();
            }

            if (kind is 0 or 1 or 4 or 5 or 6)
            {
                b[2] = cursor.SignedByte();
                b[3] = cursor.SignedByte();
                var word = cursor.Word();
                s[0] = word & 2047;
                b[4] = word >> 11;
                if ((flags & 16) != 0)
                {
                    integers[2] = cursor.Word();
                    integers[3] = cursor.Word();
                }
            }

            if (kind == 2 || (kind is 4 or 5 && s[1] != -1))
            {
                integers[0] = cursor.Integer();
                integers[1] = cursor.Integer();
            }

            if (kind == 3)
            {
                targetWords = [cursor.Word(), cursor.Word()];
                b[5] = unchecked((sbyte)targetWords[0]);
                b[6] = unchecked((sbyte)targetWords[1]);
            }

            // Native switch default consumes no additional bytes. The reduced
            // originals author three unreferenced kind-seven records.
            actions[i] = new PgAnimationAction(offset, cursor.Offset - offset, cursor.Hex(offset), i, packed, kind,
                flags, b, s, integers, targetWords);
        }

        var edges = new int[Count(ref cursor, 1, ref elements)];
        for (var i = 0; i < edges.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            edges[i] = cursor.Byte();
        }

        var nodes = new PgAnimationNode[Count(ref cursor, 8, ref elements)];
        for (var i = 0; i < nodes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var offset = cursor.Offset;
            var packed = cursor.Word();
            var x = cursor.Short();
            var y = cursor.Short();
            var action = cursor.Byte();
            int[] native = [packed & 1023, (packed >> 10) & 15, action, x, y, packed >> 14, 0, 0];
            nodes[i] = new PgAnimationNode(offset, cursor.Offset - offset, cursor.Hex(offset), i, packed, native,
                native[0], native[1], action, x, y, native[5]);
        }

        var areas = new PgAnimationArea[Count(ref cursor, 4, ref elements)];
        for (var i = 0; i < areas.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var offset = cursor.Offset;
            var start = cursor.Word();
            var count = cursor.Byte();
            var scene = cursor.Byte();
            areas[i] = new PgAnimationArea(offset, cursor.Offset - offset, cursor.Hex(offset), i, start, count, scene,
                [start, count, scene, 0]);
        }

        var routes = new PgAnimationRoute[Count(ref cursor, 2, ref elements)];
        for (var i = 0; i < routes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var offset = cursor.Offset;
            var start = cursor.Word();
            var retained = cursor.Word();
            routes[i] = new PgAnimationRoute(offset, cursor.Offset - offset, cursor.Hex(offset), i, start, retained);
        }

        cursor.End();
        foreach (var action in actions)
        {
            token.ThrowIfCancellationRequested();
            var b = action.NativeBytes;
            var s = action.NativeShorts;
            if (action.Kind is 0 or 1 or 4 or 5 or 6)
            {
                if (b[2] < 0 || b[3] < 0 || b[2] > clipIds.Length - b[3] || s[0] > motion.Length - b[4] ||
                    ((action.Flags & 32) != 0 && (b[4] & 1) != 0))
                {
                    throw Invalid("Action clip or motion range is invalid.");
                }
            }

            if (action.Kind == 3 && ((uint)b[5] >= (uint)routes.Length || b[6] < 0 ||
                                     routes[b[5]].AreaStart > areas.Length - 1 - b[6]))
            {
                throw Invalid("Route action target is invalid.");
            }
        }

        foreach (var node in nodes)
        {
            if (node.Action >= actions.Length)
            {
                throw Invalid("Node action reference is missing.");
            }
        }

        foreach (var route in routes)
        {
            if ((uint)route.AreaStart >= (uint)areas.Length)
            {
                throw Invalid("Route area reference is missing.");
            }
        }

        foreach (var area in areas)
        {
            token.ThrowIfCancellationRequested();
            if (area.NodeCount <= 0 || area.NodeStart > nodes.Length - area.NodeCount)
            {
                throw Invalid("Graph area node range is invalid.");
            }

            for (var i = area.NodeStart; i < area.NodeStart + area.NodeCount; i++)
            {
                var node = nodes[i];
                if (node.LinkCount == 1 && node.LinkStart >= area.NodeCount)
                {
                    throw Invalid("Direct node link is outside its area.");
                }

                if (node.LinkCount <= 1)
                {
                    continue;
                }

                if (node.LinkStart > edges.Length - node.LinkCount)
                {
                    throw Invalid("Node link list is truncated.");
                }

                for (var j = 0; j < node.LinkCount; j++)
                {
                    if (edges[node.LinkStart + j] >= area.NodeCount)
                    {
                        throw Invalid("Indexed node link is outside its area.");
                    }
                }
            }
        }

        return new PgAnimationGraphData(clipIds, motion, actions, edges, nodes, areas, routes);
    }

    private static int Count(ref Cursor cursor, int slots, ref int elements)
    {
        var count = cursor.Word();
        if (count > MaximumRecords || count > (MaximumElements - elements) / slots)
        {
            throw Invalid("Graph table count exceeds its aggregate element budget.");
        }

        elements += count * slots;
        return count;
    }

    private static InvalidDataException Invalid(string message)
    {
        return new InvalidDataException("PG graph: " + message);
    }

    private ref struct Cursor
    {
        private readonly ReadOnlySpan<byte> raw;

        public Cursor(ReadOnlySpan<byte> raw)
        {
            this.raw = raw;
            Offset = 0;
        }

        public int Offset { get; private set; }

        public ReadOnlySpan<byte> Take(int count)
        {
            if ((uint)count > (uint)(raw.Length - Offset))
            {
                throw Invalid("Truncated graph field.");
            }

            var value = raw.Slice(Offset, count);
            Offset += count;
            return value;
        }

        public int Byte()
        {
            return Take(1)[0];
        }

        public int SignedByte()
        {
            return unchecked((sbyte)Byte());
        }

        public int Word()
        {
            return BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        }

        public int Short()
        {
            return BinaryPrimitives.ReadInt16BigEndian(Take(2));
        }

        public int Integer()
        {
            return BinaryPrimitives.ReadInt32BigEndian(Take(4));
        }

        public string Hex(int start)
        {
            return Convert.ToHexStringLower(raw.Slice(start, Offset - start));
        }

        public void End()
        {
            if (Offset != raw.Length)
            {
                throw Invalid("Graph has trailing bytes.");
            }
        }
    }
}
