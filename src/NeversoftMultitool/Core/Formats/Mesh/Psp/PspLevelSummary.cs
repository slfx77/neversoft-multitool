namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

public readonly record struct PspLevelSummary(
    long FileBytes,
    uint DynamicObjectCount,
    uint TextureBlobBytes,
    uint BoxCount,
    uint StaticVertexBytes,
    uint TextureCommandCount,
    uint AuxiliaryCommandCount,
    uint Auxiliary44RecordCount,
    uint Auxiliary12RecordCount,
    uint PrimitiveShortCount,
    int CommandListCount,
    int TextureCount,
    int PrimitiveCount,
    int VertexCount,
    int TheoreticalTriangleCount,
    int FixedVertexBytes,
    int FloatVertexBytes);
