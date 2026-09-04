using System.Text.Json.Serialization;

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

/// <summary>One level record's table.</summary>
public sealed record GbaLevelEntityTableSnapshot(
    int RecordIndex,
    int RecordOffset,
    string? Name,
    int TableOffset,
    int EntityCount,
    IReadOnlyList<GbaLevelEntitySnapshot> Entities);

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

/// <summary>One named gap from the cartridge's own gap table.</summary>
public sealed record GbaGapSnapshot(int Id, string Name, int Score, string? Category, uint Flags);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(GbaLevelEntityManifest))]
internal sealed partial class GbaLevelEntityJsonContext : JsonSerializerContext;
