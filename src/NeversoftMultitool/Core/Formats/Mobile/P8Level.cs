namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8Level(
    int Index,
    int ResourceId,
    int TravelLength,
    int Environment,
    IReadOnlyList<P8PathStrip> Strips,
    IReadOnlyList<P8Placement> Placements);
