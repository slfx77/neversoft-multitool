using System.Numerics;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>
///     One surface a probe ray passed through.
/// </summary>
internal readonly record struct ProbeHit(
    float Distance,
    Vector3 Point,
    int SubmeshIndex,
    int TriangleIndex,
    string? NodeName,
    string? MeshName,
    bool IsDoubleSided,
    bool IsBackFacing,
    int AlphaMode,
    bool HasTexture);
