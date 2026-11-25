// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>Applies the equipped parts' combined removal mask to the THPS4 PS2 skin draw kicks.</summary>
internal sealed class Thps4Ps2ShopVisibility
{
    // SLUS_205.04 reserves 0x9C40 bytes for this table of EE pointers.
    private const int CornerSlots = 10_000;
    private readonly Dictionary<CasPolyRemovalDocument, HashSet<int>> _hidden = [];

    internal Thps4Ps2ShopVisibility(params CasPolyRemovalDocument[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        uint equipped = 0;
        foreach (var part in parts)
        {
            ArgumentNullException.ThrowIfNull(part);
            equipped |= part.RemovalMask;
        }
        foreach (var part in parts)
        {
            if (part.Platform != CasPolyRemovalPlatform.Ps2 || part.Version != 2)
            {
                throw new InvalidDataException("A THPS4 PS2 shop outfit requires version 2 PS2 CAS sidecars.");
            }
            var masks = new Dictionary<int, uint>();
            foreach (var entry in part.Entries)
            {
                if (entry is not CasPs2PolyRemovalEntry record || (uint)record.VertexReference >= CornerSlots)
                {
                    throw new InvalidDataException("A THPS4 PS2 CAS corner is outside the original address table.");
                }
                // 0x144644 builds the lookup in source order. Only the last record gets a bound ADC address.
                masks[record.VertexReference] = record.Mask;
            }
            _hidden[part] = masks.Where(entry => (entry.Value & equipped) != 0).Select(entry => entry.Key).ToHashSet();
        }
    }

    /// <summary>Suppresses the draw ending at each bound corner, preserving its vertices and strip winding.</summary>
    /// <returns>The number of additional draw kicks suppressed on this parsed scene.</returns>
    internal int Apply(Scene.Ps2Scene scene, CasPolyRemovalDocument part, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(part);
        token.ThrowIfCancellationRequested();
        if (!_hidden.TryGetValue(part, out var hidden))
        {
            throw new ArgumentException("The selected part does not belong to this equipped outfit.", nameof(part));
        }
        if (scene is not { MaterialVersion: 3, MeshVersion: 4, VertexVersion: 1 })
        {
            throw new InvalidDataException("The selected part requires a THPS4 PS2 source skin.");
        }
        if (hidden.Count == 0)
        {
            return 0;
        }
        var bound = new Dictionary<int, (Ps2Vertex[] Vertices, int Index)>();
        foreach (var group in scene.MeshGroups)
        {
            // 0x163288 starts each mesh group at zero. Each mesh consumes the group's continuing corner stream.
            var corner = 0;
            foreach (var mesh in group.Meshes)
            {
                token.ThrowIfCancellationRequested();
                for (var index = 0; index < mesh.Vertices.Length; index++, corner++)
                {
                    if (mesh.Vertices[index].HasSkinData && hidden.Contains(corner))
                    {
                        // 0x165434 registers only skinned corners. A later group can replace this binding.
                        bound[corner] = (mesh.Vertices, index);
                    }
                }
            }
        }
        token.ThrowIfCancellationRequested();
        var changed = 0;
        foreach (var (vertices, index) in bound.Values)
        {
            var v = vertices[index];
            if (!v.IsStripRestart)
            {
                // 0x144988 writes 0xC000 to the ADC word. The GS still enqueues this complete source vertex.
                vertices[index] = new Ps2Vertex(v.Position, v.Normal, v.R, v.G, v.B, v.A, v.U, v.V,
                    v.HasNormal, v.HasColor, v.HasUV, isStripRestart: true, v.BoneIndex0, v.BoneIndex1,
                    v.BoneIndex2, v.BoneWeight0, v.BoneWeight1, v.BoneWeight2, v.HasSkinData);
                changed++;
            }
        }
        return changed;
    }
}
