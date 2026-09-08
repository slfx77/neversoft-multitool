namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record PsxPlacedCoplanarOverlayResult(
    IReadOnlyDictionary<PsxPlacedFaceInstanceKey, PsxCoplanarOverlayAssignment> Assignments,
    IReadOnlyList<PsxCrossFileCoplanarPair> AcceptedPairs,
    IReadOnlyList<PsxCrossFileCoplanarDetection> DetectedPairs);
