// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Colour-stack sources around the original OBJECT node that owns this leaf.</summary>
internal readonly record struct Ps2GeomSectorColour(uint Sector, uint? AboveSector, uint? BelowSector)
{
    private const uint Null = uint.MaxValue;
    private const int NodeSize = 0x50;

    internal readonly record struct Leaf(uint Checksum, uint Colour, Ps2GeomSectorColour? SectorColour)
    {
        internal Ps2WorldzoneLeafBounds? Bounds { get; init; }
    }

    /// <summary>Indexes real node offsets, independently of flattened PAK leaf and batch order.</summary>
    internal static Dictionary<int, Leaf> ReadTree(byte[] data, int baseOffset)
    {
        var leaves = new Dictionary<int, Leaf>();
        if (baseOffset < 0 || baseOffset > data.Length - sizeof(uint))
        {
            return leaves;
        }
        var root = Read(baseOffset);
        var sectors = new HashSet<uint>();
        var duplicateSectors = new HashSet<uint>();
        var visited = new HashSet<uint>();
        var stack = new Stack<(uint Offset, Ps2GeomSectorColour Path, bool Excluded, uint Parent)>();
        stack.Push((root, default, false, Null));
        var ordinarySectors = new Dictionary<uint, Ps2WorldzoneNodeBounds>();
        while (stack.TryPop(out var next))
        {
            var (offset, path, excluded, parent) = next;
            if ((offset & 15) != 0 || ((long)offset - root) % NodeSize != 0 ||
                (long)baseOffset + offset > data.Length - NodeSize || !visited.Add(offset))
            {
                // A broken or shared link cannot establish one original parent for the subtree.
                return [];
            }
            var start = (int)offset + baseOffset;
            var flags = Read(start + 0x1C);
            var sibling = Read(start + 0x28);
            if (sibling != Null)
            {
                stack.Push((sibling, path, excluded, parent));
            }
            // Alternative LOD and instanced/skeletal geometry have their own traversal and context.
            // Do not claim ordinary stack ownership through one of those nodes.
            var nextLod = Read(start + 0x4C);
            if (nextLod != Null)
            {
                stack.Push((nextLod, path, true, Null));
            }
            excluded |= (flags & 0x1800) != 0 || nextLod != Null;
            // The ordinary static sector route uses its authored bounds followed by its leaf bounds.
            if (!excluded && parent == root && flags == 5 &&
                Ps2WorldzoneNodeBounds.Read(data.AsSpan(start, NodeSize)) is { } sectorBounds)
            {
                ordinarySectors.Add(offset, sectorBounds);
            }
            if ((flags & 4) != 0)
            {
                var checksum = Read(start + 0x30);
                if (path.Sector != 0 || checksum == 0)
                {
                    excluded = true;
                }
                if (!sectors.Add(checksum))
                {
                    duplicateSectors.Add(checksum);
                }
                path = path with { Sector = checksum };
            }
            else if ((flags & 16) != 0 && offset != root)
            {
                // SLUS_212.95 0x1D069C pushes the word at +0x3C and 0x1D0994 pops it.
                // The sector's own colour is replaced by SetColor. Deeper source colours take precedence.
                var colour = Read(start + 0x3C);
                path = path.Sector == 0 ? path with { AboveSector = colour } : path with { BelowSector = colour };
            }
            if ((flags & 2) != 0)
            {
                leaves.Add(start, new Leaf(Read(start + 0x30), Read(start + 0x3C),
                    !excluded && path.Sector != 0 ? path : null)
                {
                    // Other rendering contexts (transforms, sky, object lights, reflection, billboard,
                    // skinned/instanced nodes and alternate fog) do not share these world-space planes.
                    Bounds = !excluded && (flags & 0x0808F828) == 0 &&
                        ordinarySectors.TryGetValue(parent, out var sector) &&
                        Ps2WorldzoneNodeBounds.Read(data.AsSpan(start, NodeSize)) is { } bounds
                            ? new Ps2WorldzoneLeafBounds(sector, bounds) : null
                });
            }
            else
            {
                var child = Read(start + 0x20);
                if (child != Null)
                {
                    stack.Push((child, path, excluded, offset));
                }
            }
        }
        if (duplicateSectors.Count != 0)
        {
            foreach (var leaf in leaves.Where(pair => pair.Value.SectorColour is { } colour &&
                         duplicateSectors.Contains(colour.Sector)).ToArray())
            {
                leaves[leaf.Key] = leaf.Value with { SectorColour = null };
            }
        }
        return leaves;

        uint Read(int address) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(address));
    }
}
