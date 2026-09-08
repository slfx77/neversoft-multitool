using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>A parsed, decoded traffic model shared by every placement of it.</summary>
internal sealed record PsxPlacedTrafficSource(
    string CompanionName,
    byte[] Bytes,
    PsxMeshFile MeshFile,
    PsxAnimFile AnimationFile,
    PsxAnimation Animation);
