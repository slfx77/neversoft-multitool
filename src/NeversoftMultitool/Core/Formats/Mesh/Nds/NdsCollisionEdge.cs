namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     One link of the edge network: a segment plus its neighbours in the chain.
/// </summary>
public readonly record struct NdsCollisionEdge(
    int V0,
    int V1,
    int Next,
    int Previous,
    int Kind,
    int Flags,
    ushort Parameter)
{
    public const int NoNeighbour = 0xFFFF;

    public bool IsChainHead => Previous == NoNeighbour;
    public bool IsChainTail => Next == NoNeighbour;
}
