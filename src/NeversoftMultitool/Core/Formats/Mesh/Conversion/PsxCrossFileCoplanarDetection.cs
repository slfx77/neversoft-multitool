namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal readonly record struct PsxCrossFileCoplanarDetection(
    PsxFaceInstanceKey LevelFace,
    PsxPlacedFaceInstanceKey BankFace,
    bool BankFaceSelected);
