using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Replay;

internal readonly record struct ReplayVertexSource(
    Vector3 Position,
    Vector3 Normal,
    bool HasNormal,
    float U,
    float V,
    bool HasUv,
    int OutputFullAddress,
    int DuplicateFullAddress,
    byte OutputAddress,
    byte DuplicateAddress,
    bool OutputNoKick,
    bool DuplicateNoKick)
{
    /// <summary>The joints that move the corner, or null when the file names none that can be read.</summary>
    internal ReplayInfluences? Joints { get; init; }
}
