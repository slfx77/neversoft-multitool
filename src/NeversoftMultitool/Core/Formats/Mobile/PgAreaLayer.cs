namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgAreaLayer(int Index, int ResourceId, IReadOnlyList<PgPlacement> Placements);
