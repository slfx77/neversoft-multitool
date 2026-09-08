namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal readonly record struct PsxCrossFileCoplanarPair(
    PsxFaceInstanceKey LevelFace,
    PsxPlacedFaceInstanceKey BankFace,
    float SharedAreaFraction,
    float AdmittedTriangleSharedAreaFraction,
    float PlaneDistanceDelta);
