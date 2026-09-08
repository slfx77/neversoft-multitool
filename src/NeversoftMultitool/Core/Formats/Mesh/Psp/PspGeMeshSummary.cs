namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Structural census for one validated PSP GE mesh payload.</summary>
/// <param name="PayloadOffset">Byte offset of the unique payload in its containing file.</param>
/// <param name="PayloadSize">Payload bytes from magic through the end of the vertex buffer.</param>
/// <param name="PrimitiveCount">Number of PSP GE PRIM commands.</param>
/// <param name="VertexCount">Total sequential vertex records consumed.</param>
/// <param name="WeightedVertexCount">Records whose VTYPE carries one or more weight slots.</param>
/// <param name="TheoreticalTriangleCount">List/strip triangles before geometric degenerates are removed.</param>
/// <param name="WeightStatistics">Declared-width and positive-weight cardinality histograms.</param>
public readonly record struct PspGeMeshSummary(
    int PayloadOffset,
    int PayloadSize,
    int PrimitiveCount,
    int VertexCount,
    int WeightedVertexCount,
    int TheoreticalTriangleCount,
    PspGeWeightStatistics WeightStatistics);
