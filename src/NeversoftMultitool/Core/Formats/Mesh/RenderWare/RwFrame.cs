using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>
///     Frame in the RW frame hierarchy (FrameList).
///     Contains local rotation matrix (3×3), position, and parent index.
/// </summary>
public sealed class RwFrame
{
    public required Matrix4x4 LocalTransform { get; init; }
    public required int ParentIndex { get; init; }
    public required int Flags { get; init; }

    /// <summary>Complete owned frame 0x108 storage, when observed; this does not admit native animation.</summary>
    public RwFrameAnimationData? AnimationData { get; init; }
}
