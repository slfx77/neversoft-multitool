namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>An authored adjacency block and the instances it references.</summary>
/// <param name="Offset">Relative to the adjacency block, not metadata or outer-file start.</param>
public sealed record ThugGameMidletAdjacencyList(int Index, int Offset, int EndOffset, IReadOnlyList<int> InstanceIds);
