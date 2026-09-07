namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Records exact loose or root-WAD GEOM ownership read from Tony Hawk's
///     Underground PS2 shipping <c>SKATE5/Scripts/game/Levels.qb</c>.
///     Basenames keep exported diagnostics independent of the host build path.
/// </summary>
public sealed record ThugPs2LevelCompositionMetadata(
    string StructureName,
    string LevelSceneName,
    string? SkySceneName,
    string? OuterShellSceneName,
    bool IsNetworkVariant)
    : NativeRenderMetadata("thug_ps2_level_composition");
