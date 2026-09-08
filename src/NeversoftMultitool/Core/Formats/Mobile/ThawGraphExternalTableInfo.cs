namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawGraphExternalTableInfo(
    int MemberIndex,
    int FlatRootStart,
    IReadOnlyList<ThawGraphNodeBinding?> Roots);
