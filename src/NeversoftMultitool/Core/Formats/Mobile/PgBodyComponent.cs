namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgBodyComponent(int Index, int Offset, int Part, int Flags, IReadOnlyList<int[]> Pairs);
