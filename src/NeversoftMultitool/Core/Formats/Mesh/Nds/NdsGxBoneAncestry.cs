// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Records position matrices stored by the bones list and their unambiguous draw descendants.</summary>
internal sealed class NdsGxBoneAncestry
{
    // A detached observation also blocks later associations for the same draw.
    private readonly HashSet<int> _uncollapsible = [];

    internal Dictionary<int, Matrix4x4> Matrices { get; } = [];
    internal Dictionary<int, int> Parents { get; } = [];

    internal void Store(int provenance, Matrix4x4 matrix)
    {
        if (_uncollapsible.Contains(provenance))
        {
            return;
        }
        if (!Matrices.TryAdd(provenance, matrix) && Matrices[provenance] != matrix)
        {
            Matrices.Remove(provenance);
            Associate(provenance, -1);
            return;
        }

        Associate(provenance, provenance);
    }

    internal void AssociateDraw(int provenance, int previous) =>
        Associate(provenance, Parents.GetValueOrDefault(previous, -1));

    private void Associate(int provenance, int bone)
    {
        if (_uncollapsible.Contains(provenance))
        {
            return;
        }
        if (bone == -1 || !Parents.TryAdd(provenance, bone) && Parents[provenance] != bone)
        {
            Parents.Remove(provenance);
            _uncollapsible.Add(provenance);
        }
    }
}
