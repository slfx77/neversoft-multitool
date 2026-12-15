// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>The box a scene file stores for one of its objects.</summary>
/// <param name="Centre">The middle of the box.</param>
/// <param name="HalfExtents">Half the box's size.</param>
internal readonly record struct Ps2GeomObjectBox(Vector3 Centre, Vector3 HalfExtents);

/// <summary>Reads the boxes of a PS2 scene's objects, by object checksum.</summary>
/// <remarks>
///     THUG source, Gfx/NGPS/NX/geomnode.cpp: <c>CGeomNode::GetBoundingBox</c> follows the first child of a node whose sphere
///     is unbounded until it meets a node with a box of its own.
/// </remarks>
internal static class Ps2GeomObjectBoxes
{
    private const int NodeBytes = 80;
    private const int None = -1;
    private const float UnboundedRadius = 1e10f;

    /// <summary>Reads every object's box.</summary>
    /// <param name="data">The whole <c>.geom.ps2</c> file.</param>
    /// <exception cref="InvalidDataException">A node lies outside the file, or two objects have the same checksum.</exception>
    internal static IReadOnlyDictionary<uint, Ps2GeomObjectBox> Read(ReadOnlySpan<byte> data)
    {
        var start = data.Length < sizeof(int) ? -1 : BinaryPrimitives.ReadInt32LittleEndian(data);
        if (start < 0 || start > data.Length - sizeof(int))
        {
            throw new InvalidDataException("The scene's nodes lie outside the file.");
        }

        var tree = data[start..];
        var boxes = new Dictionary<uint, Ps2GeomObjectBox>();
        var visited = new HashSet<int>();
        var pending = new Stack<int>();
        pending.Push(BinaryPrimitives.ReadInt32LittleEndian(tree));
        while (pending.TryPop(out var offset))
        {
            if (offset == None || !visited.Add(offset))
            {
                continue;
            }

            var node = Node(tree, offset);
            pending.Push(node.Sibling);
            if (!node.IsLeaf)
            {
                pending.Push(node.Child);
            }

            if (node.IsObject && !boxes.TryAdd(node.Checksum, BoxOf(tree, node)))
            {
                throw new InvalidDataException($"The scene has two objects 0x{node.Checksum:X8}.");
            }
        }

        return boxes;
    }

    private static Ps2GeomObjectBox BoxOf(ReadOnlySpan<byte> tree, NodeFields node)
    {
        for (var depth = 0; !node.IsLeaf && node.Radius >= UnboundedRadius; depth++)
        {
            if (node.Child == None || depth * NodeBytes > tree.Length)
            {
                throw new InvalidDataException($"The scene's object 0x{node.Checksum:X8} has no box.");
            }

            node = Node(tree, node.Child);
        }

        return new Ps2GeomObjectBox(node.Centre, node.HalfExtents);
    }

    private static NodeFields Node(ReadOnlySpan<byte> tree, int offset)
    {
        if (offset < 0 || offset > tree.Length - NodeBytes)
        {
            throw new InvalidDataException("A node of the scene lies outside the file.");
        }

        var node = tree.Slice(offset, NodeBytes);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(node[0x1C..]);
        return new NodeFields(Vector(node), BinaryPrimitives.ReadSingleLittleEndian(node[0x0C..]), Vector(node[0x10..]),
            (flags & Ps2GeomFile.NodeFlagLeaf) != 0, (flags & Ps2GeomFile.NodeFlagObject) != 0,
            BinaryPrimitives.ReadInt32LittleEndian(node[0x20..]), BinaryPrimitives.ReadInt32LittleEndian(node[0x28..]),
            BinaryPrimitives.ReadUInt32LittleEndian(node[0x30..]));
    }

    private static Vector3 Vector(ReadOnlySpan<byte> data) => new(BinaryPrimitives.ReadSingleLittleEndian(data),
        BinaryPrimitives.ReadSingleLittleEndian(data[4..]), BinaryPrimitives.ReadSingleLittleEndian(data[8..]));

    private readonly record struct NodeFields(Vector3 Centre, float Radius, Vector3 HalfExtents, bool IsLeaf, bool IsObject,
        int Child, int Sibling, uint Checksum);
}
