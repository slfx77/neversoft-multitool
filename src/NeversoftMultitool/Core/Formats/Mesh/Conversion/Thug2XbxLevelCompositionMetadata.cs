namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Records an exact THUG2 Xbox/Windows main/sky join selected from a
///     fingerprinted final-build manifest pair. Basenames and the stable layout
///     label keep exported diagnostics independent of the host build path. The
///     levels of Disney's Extreme Skate Adventure for the Xbox are put together
///     the same way from their own list, and some of those have no sky.
/// </summary>
public sealed record Thug2XbxLevelCompositionMetadata(
    string SourceLayout,
    string BuildLabel,
    string StructureName,
    string LevelSceneName,
    string? SkySceneName,
    bool IsNetworkVariant)
    : NativeRenderMetadata("thug2_xbx_level_composition");
