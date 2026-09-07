namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Records the exact GEOM ownership selected jointly from Tony Hawk's
///     Underground 2 PS2's shipping level and menu manifests.
///     Basenames keep exported diagnostics independent of the host build path.
/// </summary>
public sealed record Thug2Ps2LevelCompositionMetadata(
    string StructureName,
    string LevelSceneName,
    string SkySceneName,
    bool IsNetworkVariant)
    : NativeRenderMetadata("thug2_ps2_level_composition");
