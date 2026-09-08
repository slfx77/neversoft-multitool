using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>A traffic CSuper instance at its authored road spawn position.</summary>
internal sealed record PsxPlacedTrafficPlacement(
    int TriggerNodeIndex,
    int RoadNodeIndex,
    int SubType,
    bool InitiallyCreated,
    Matrix4x4 RootTransform,
    PsxPlacedTrafficSource Source);
