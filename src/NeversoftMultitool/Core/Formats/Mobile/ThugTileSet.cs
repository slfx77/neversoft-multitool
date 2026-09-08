namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugTileSet(string Name, ThugImage Image, IReadOnlyList<int[]> Modules);
