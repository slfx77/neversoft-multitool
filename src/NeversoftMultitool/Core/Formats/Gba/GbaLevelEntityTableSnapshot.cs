namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>One level record's table.</summary>
public sealed record GbaLevelEntityTableSnapshot(
    int RecordIndex,
    int RecordOffset,
    string? Name,
    int TableOffset,
    int EntityCount,
    IReadOnlyList<GbaLevelEntitySnapshot> Entities);
