// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>Applies the equipped parts' combined removal mask to the draw kicks of PS2 skins.</summary>
/// <remarks>
///     A sidecar names vertices by their place in the skin. THPS4 starts counting again at every mesh group. Underground counts
///     through the whole file (<c>skinnedVertexCount</c> in its <c>LoadMeshes</c>).
/// </remarks>
internal sealed class Ps2OutfitVisibility
{
    // SLUS_205.04 reserves 0x9C40 bytes for this table of EE pointers.
    private const int CornerSlots = 10_000;
    private readonly Dictionary<CasPolyRemovalDocument, HashSet<int>> _hidden = [];

    internal Ps2OutfitVisibility(params CasPolyRemovalDocument[] parts)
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
                throw new InvalidDataException("A PS2 outfit requires version 2 PS2 CAS sidecars.");
            }
            var masks = new Dictionary<int, uint>();
            foreach (var entry in part.Entries)
            {
                if (entry is not CasPs2PolyRemovalEntry record || (uint)record.VertexReference >= CornerSlots)
                {
                    throw new InvalidDataException("A PS2 CAS corner is outside the original address table.");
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
        if ((scene.MaterialVersion, scene.MeshVersion, scene.VertexVersion) is not ((3, 4, 1) or (5, 6, 1) or (6, 6, 1)))
        {
            throw new InvalidDataException("The selected part requires a PS2 source skin.");
        }
        if (hidden.Count == 0)
        {
            return 0;
        }
        var bound = new Dictionary<int, (Ps2Vertex[] Vertices, int Index)>();
        var corner = 0;
        foreach (var group in scene.MeshGroups)
        {
            if (scene.MeshVersion == 4)
            {
                // 0x163288 starts each mesh group at zero. Each mesh consumes the group's continuing corner stream.
                corner = 0;
            }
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
