namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Which picture of a level a 2D view is showing.</summary>
public enum Level2dLayer
{
    /// <summary>The authored artwork, as the game shipped it. No collision, no mesh.</summary>
    Art,

    /// <summary>The collision surface, rendered isometrically and tinted by material.</summary>
    CollisionHeightfield,

    /// <summary>The collision lattice and material tint drawn over the authored art.</summary>
    CollisionOverArt,

    /// <summary>A game's native collision debug picture; does not imply an occupancy or physics model.</summary>
    CollisionDiagnostic
}
