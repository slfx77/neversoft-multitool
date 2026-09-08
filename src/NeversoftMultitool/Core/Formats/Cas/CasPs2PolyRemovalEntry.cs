namespace NeversoftMultitool.Core.Formats.Cas;

/// <summary>
///     PS2 records identify a vertex-table reference. Resolving it to the DMA-chain ADC bit that
///     suppresses a polygon is deliberately outside the metadata parser.
/// </summary>
public sealed record CasPs2PolyRemovalEntry(uint Mask, int VertexReference)
    : CasPolyRemovalEntry(Mask);
