using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.N64;

/// <summary>
///     One triangle offered to the detector, already in export space. The
///     ROM-facing overload builds these from a shell plus its placements; the
///     synthetic overload lets tests supply them directly.
/// </summary>
internal sealed record N64OverlayCandidateSource(
    N64TriangleInstanceKey Key,
    Vector3[] Points,
    int TextureSlot,
    ushort FaceFlags);
