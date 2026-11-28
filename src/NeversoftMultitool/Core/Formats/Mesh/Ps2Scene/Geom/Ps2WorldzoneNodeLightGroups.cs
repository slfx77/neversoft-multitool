// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Collects consistent original sector-name to light-group associations across the zone's node arrays.</summary>
internal sealed class Ps2WorldzoneNodeLightGroups
{
    private readonly Dictionary<uint, uint> _groups = [];
    private readonly HashSet<uint> _unknown = [];

    internal IReadOnlyDictionary<uint, uint> Groups => _groups;

    internal void Add(uint node, uint? group)
    {
        if (_unknown.Contains(node))
        {
            return;
        }
        if (group is not { } value || value == 0 || _groups.TryGetValue(node, out var previous) && previous != value)
        {
            _unknown.Add(node);
            _groups.Remove(node);
            return;
        }
        _groups[node] = value;
    }
}
