namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>One entity record, as inspection JSON.</summary>
/// <remarks>
///     Named by index past the first two on purpose — see
///     <see cref="GbaLevelEntity" /> for what is and is not established.
/// </remarks>
public sealed record GbaLevelEntitySnapshot(
    int WorldX,
    int WorldY,
    int CellX,
    int CellY,
    int Field2,
    int Field3,
    int Field4,
    int Field5,
    int Field6,
    int Field7,
    int Type,
    bool IsGap,
    int? GapId,
    string? GapName,
    int? GapScore,
    string? GapCategory);
