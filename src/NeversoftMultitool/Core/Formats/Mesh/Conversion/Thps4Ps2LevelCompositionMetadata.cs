namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Records the exact loose GEOM ownership read from THPS4 PS2's shipping
///     <c>SKATE4/Scripts/Levels.qb</c>. Basenames keep exported diagnostics
///     independent of the host build path.
/// </summary>
public sealed record Thps4Ps2LevelCompositionMetadata(
    string StructureName,
    string LevelSceneName,
    string? SkySceneName,
    string? OuterShellSceneName)
    : NativeRenderMetadata("thps4_ps2_level_composition");
