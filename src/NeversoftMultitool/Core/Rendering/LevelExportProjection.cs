namespace NeversoftMultitool.Core.Rendering;

/// <summary>How a level render frames the world.</summary>
public enum LevelExportProjection
{
    /// <summary>Straight down. Reads as a floor plan.</summary>
    Orthographic,

    /// <summary>Equal foreshortening on all three axes — the classic game view.</summary>
    Isometric,

    /// <summary>Unequal foreshortening: shallower, so walls stay readable.</summary>
    Trimetric
}
