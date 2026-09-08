using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>
///     Checks the raw THPS4 PS2 GEOM/COL object identity, not merely overlapping
///     world bounds. All 9,545 render objects in the thirteen authored mains and
///     two shells have one same-checksum collision object, with matching bounds.
///     Editor mains are dictionary-space assets; this does not instantiate parks.
/// </summary>
internal static class Thps4Ps2CollisionAlignment
{
    private const uint Leaf = 1 << 1;
    private const uint Object = 1 << 2;
    private const uint Transformed = 1 << 3;
    private const uint Instance = 1 << 12;
    private const int NodeSize = 80;

    internal static bool Matches(
        ReadOnlySpan<byte> geomData,
        Ps2GeomScene renderScene,
        ColScene collision,
        out int matchedRenderObjects,
        CancellationToken cancellationToken = default)
    {
        matchedRenderObjects = 0;
        cancellationToken.ThrowIfCancellationRequested();
        if (geomData.Length < 20 || collision.Version != 8
                                 || renderScene.Leaves.Count == 0 || collision.Objects.Length == 0)
        {
            return false;
        }

        var collisionObjects = new Dictionary<uint, ColObject>();
        foreach (var obj in collision.Objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!collisionObjects.TryAdd(obj.Checksum, obj)
                || !IsFinite(obj.BBoxMin) || !IsFinite(obj.BBoxMax)
                || obj.BBoxMin.X > obj.BBoxMax.X
                || obj.BBoxMin.Y > obj.BBoxMax.Y
                || obj.BBoxMin.Z > obj.BBoxMax.Z)
            {
                return false;
            }

            foreach (var vertex in obj.Vertices)
            {
                if (!IsFinite(vertex))
                {
                    return false;
                }
            }
        }

        var dataOffset = BinaryPrimitives.ReadInt32LittleEndian(geomData);
        if (dataOffset < 0 || dataOffset > geomData.Length - sizeof(int))
        {
            return false;
        }

        var rootOffset = BinaryPrimitives.ReadInt32LittleEndian(geomData[dataOffset..]);
        var pending = new Stack<(int Offset, uint? ParentObject)>();
        var visited = new HashSet<int>();
        var renderObjects = new HashSet<uint>();
        var positionsByObject = new Dictionary<uint, List<Vector3>>();
        var leafIndex = 0;
        pending.Push((rootOffset, null));
        while (pending.Count != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            var relative = current.Offset;
            var absolute = (long)dataOffset + relative;
            if (relative < 0 || (absolute & 15) != 0
                             || absolute > geomData.Length - NodeSize || !visited.Add(relative))
            {
                return false;
            }

            var node = geomData.Slice((int)absolute, NodeSize);
            var center = ReadVector(node);
            var radius = BinaryPrimitives.ReadSingleLittleEndian(node[12..]);
            var extent = ReadVector(node[16..]);
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(node[28..]);
            var child = BinaryPrimitives.ReadInt32LittleEndian(node[32..]);
            var sibling = BinaryPrimitives.ReadInt32LittleEndian(node[40..]);
            var checksum = BinaryPrimitives.ReadUInt32LittleEndian(node[48..]);
            var nextLod = BinaryPrimitives.ReadInt32LittleEndian(node[76..]);
            var owner = (flags & Object) != 0 ? checksum : current.ParentObject;
            if (!IsFinite(center) || !float.IsFinite(radius) || radius < 0
                || !IsFinite(extent) || extent.X < 0 || extent.Y < 0 || extent.Z < 0
                || (flags & (Transformed | Instance)) != 0)
            {
                return false;
            }

            if ((flags & Object) != 0)
            {
                if ((flags & Leaf) != 0 || !renderObjects.Add(checksum)
                                        || !collisionObjects.TryGetValue(checksum, out var obj)
                                        || !BoundsMatch(center, extent, obj.BBoxMin, obj.BBoxMax))
                {
                    return false;
                }
            }

            if ((flags & Leaf) != 0)
            {
                // The selected renderScene must describe these same raw leaves,
                // in the existing parser's traversal order. Do not re-decode VIF
                // here or introduce a second rendering parser.
                var dma = (long)dataOffset + child;
                if (owner == null || child < 0 || dma < 0 || dma > geomData.Length - 16
                    || leafIndex >= renderScene.Leaves.Count)
                {
                    return false;
                }

                var qwc = BinaryPrimitives.ReadUInt16LittleEndian(geomData[(int)dma..]);
                if (dma + 16L + qwc * 16L > geomData.Length)
                {
                    return false;
                }

                var parsed = renderScene.Leaves[leafIndex++];
                if (parsed.Checksum != checksum || parsed.Flags != flags
                                                || parsed.GroupChecksum !=
                                                BinaryPrimitives.ReadUInt32LittleEndian(node[44..])
                                                || parsed.Colour != BinaryPrimitives.ReadUInt32LittleEndian(node[60..])
                                                || parsed.TextureChecksum !=
                                                BinaryPrimitives.ReadUInt32LittleEndian(node[68..])
                                                || parsed.BoundingSphere != new Vector4(center, radius)
                                                || parsed.Vertices.Length == 0)
                {
                    return false;
                }

                foreach (var vertex in parsed.Vertices)
                {
                    if (!IsFinite(vertex.Position))
                    {
                        return false;
                    }
                }

                if (!positionsByObject.TryGetValue(owner.Value, out var positions))
                {
                    positions = [];
                    positionsByObject.Add(owner.Value, positions);
                }

                positions.AddRange(parsed.Vertices.Select(static vertex => vertex.Position));
            }

            // Match Ps2ObjectMdlParser.WalkNodeTree's child/sibling/LOD order.
            if (nextLod != -1)
            {
                pending.Push((nextLod, current.ParentObject));
            }

            if (sibling != -1)
            {
                pending.Push((sibling, current.ParentObject));
            }

            if ((flags & Leaf) == 0 && child != -1)
            {
                pending.Push((child, owner));
            }
        }

        if (leafIndex != renderScene.Leaves.Count || renderObjects.Count == 0
                                                  || !HasCoordinateAnchor(positionsByObject, collisionObjects,
                                                      cancellationToken))
        {
            return false;
        }

        matchedRenderObjects = renderObjects.Count;
        return true;
    }

    private static bool HasCoordinateAnchor(
        IReadOnlyDictionary<uint, List<Vector3>> renderObjects,
        IReadOnlyDictionary<uint, ColObject> collisionObjects,
        CancellationToken cancellationToken)
    {
        // VIF encodes positions at 1/16 unit; half a step (1/32) is enough
        // for a nondegenerate triangle anchor in every one of the 15 authored
        // assets. Require all three vertices from the SAME checksum object.
        // This is a coordinate-space anchor, not a claim that collision and
        // visual topology are identical: 160 nonempty objects
        // have no shared vertex, and many shell objects have empty collision.
        foreach (var (checksum, positions) in renderObjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!collisionObjects.TryGetValue(checksum, out var collision)
                || collision.Faces.Length == 0 || collision.Vertices.Length == 0)
            {
                continue;
            }

            var grid = new Dictionary<VertexCell, List<Vector3>>();
            foreach (var position in positions)
            {
                if (!VertexCell.TryCreate(position, out var cell))
                {
                    return false;
                }

                if (!grid.TryGetValue(cell, out var points))
                {
                    points = [];
                    grid.Add(cell, points);
                }

                points.Add(position);
            }

            var matches = new Dictionary<int, Vector3?>();
            foreach (var face in collision.Faces)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((uint)face.V0 >= collision.Vertices.Length
                    || (uint)face.V1 >= collision.Vertices.Length
                    || (uint)face.V2 >= collision.Vertices.Length)
                {
                    return false;
                }

                var a = collision.Vertices[face.V0];
                var b = collision.Vertices[face.V1];
                var c = collision.Vertices[face.V2];
                if (ModelDocumentGeometryAdapter.IsDegenerate(a, b, c))
                {
                    continue;
                }

                var renderA = Match(face.V0);
                var renderB = Match(face.V1);
                var renderC = Match(face.V2);
                if (renderA is { } ra && renderB is { } rb && renderC is { } rc
                    && !ModelDocumentGeometryAdapter.IsDegenerate(ra, rb, rc))
                {
                    return true;
                }
            }

            continue;

            Vector3? Match(int index)
            {
                if (matches.TryGetValue(index, out var cached))
                {
                    return cached;
                }

                var position = collision.Vertices[index];
                if (!VertexCell.TryCreate(position, out var cell))
                {
                    return null;
                }

                var closestDistance = float.PositiveInfinity;
                Vector3? closest = null;
                for (var x = -1; x <= 1; x++)
                {
                    for (var y = -1; y <= 1; y++)
                    {
                        for (var z = -1; z <= 1; z++)
                {
                    if (!grid.TryGetValue(new VertexCell(cell.X + x, cell.Y + y, cell.Z + z), out var candidates))
                            {
                                continue;
                            }

                            foreach (var candidate in candidates)
                    {
                        var delta = Vector3.Abs(position - candidate);
                        var distance = MathF.Max(MathF.Max(delta.X, delta.Y), delta.Z);
                        if (distance > 1f / 32f || distance >= closestDistance)
                                {
                                    continue;
                                }

                                closestDistance = distance;
                        closest = candidate;
                    }
                }
                    }
                }

                matches.Add(index, closest);
                return closest;
            }
        }

        return false;
    }

    private static bool BoundsMatch(Vector3 center, Vector3 extent, Vector3 min, Vector3 max)
    {
        return CoordinateMatches(center.X, extent.X, min.X, false)
               && CoordinateMatches(center.Y, extent.Y, min.Y, false)
               && CoordinateMatches(center.Z, extent.Z, min.Z, false)
               && CoordinateMatches(center.X, extent.X, max.X, true)
               && CoordinateMatches(center.Y, extent.Y, max.Y, true)
               && CoordinateMatches(center.Z, extent.Z, max.Z, true);
    }

    private static bool CoordinateMatches(float center, float extent, float actual, bool upper)
    {
        // GEOM stores center and half-extent; COL stores min/max. Reconstructing
        // a bound incurs float rounding. The whole 15-payload comparison requires
        // at most one float ULP at the largest participating magnitude (including
        // cancellation near zero), not a world-size-independent epsilon.
        var expected = upper ? center + extent : center - extent;
        var scale = MathF.Max(MathF.Max(MathF.Abs(center), extent), MathF.Abs(actual));
        var ulp = MathF.BitIncrement(scale) - scale;
        return float.IsFinite(expected) && float.IsFinite(ulp)
                                        && Math.Abs((double)actual - expected) <= ulp;
    }

    private static Vector3 ReadVector(ReadOnlySpan<byte> bytes)
    {
        return new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(bytes),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]));
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private readonly record struct VertexCell(int X, int Y, int Z)
    {
        internal static bool TryCreate(Vector3 position, out VertexCell cell)
        {
            cell = default;
            var x = Math.Floor((double)position.X * 16);
            var y = Math.Floor((double)position.Y * 16);
            var z = Math.Floor((double)position.Z * 16);
            // Leave one cell on each side for the bounded neighbor search.
            if (!InRange(x) || !InRange(y) || !InRange(z))
            {
                return false;
            }

            cell = new VertexCell((int)x, (int)y, (int)z);
            return true;

            static bool InRange(double value)
            {
                return double.IsFinite(value) && value >= int.MinValue + 1d && value <= int.MaxValue - 1d;
            }
        }
    }
}
