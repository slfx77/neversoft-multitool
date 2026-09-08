namespace NeversoftMultitool.Core.Formats.Gba;

/// <summary>Schema-v1 inspection output for a ROM's entity tables.</summary>
public sealed record GbaLevelEntityManifest(
    int SchemaVersion,
    string Source,
    int SourceBytes,
    int TableField,
    int RecordBytes,
    int RawUnitsPerCell,
    int LevelRecordCount,
    int EntityCount,
    string FieldInterpretationStatus,
    string GeometryApplicationStatus,
    IReadOnlyList<GbaLevelEntityTableSnapshot> Levels,
    int GapTableOffset,
    int GapNameCount,
    int GapCategoryCount,
    int GapEntityCount,
    int UnresolvedGapEntityCount,
    IReadOnlyList<GbaGapSnapshot> Gaps);
