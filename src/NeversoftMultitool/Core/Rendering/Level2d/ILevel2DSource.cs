namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>
///     A level that can be shown without converting it to 3D.
/// </summary>
/// <remarks>
///     Most level formats are geometry and have no such picture; this exists for the
///     ones authored as a finished image. THPS2 GBA is the case that motivates it —
///     its levels ARE pre-rendered isometric art, and building a collision surface to
///     look at one is a detour through a lossier representation.
/// </remarks>
public interface ILevel2DSource
{
    /// <summary>The layers this level can render, in display order. Never empty.</summary>
    IReadOnlyList<Level2dLayer> Layers { get; }

    /// <summary>A short name for the level, for export stems and status lines.</summary>
    string DisplayName { get; }

    /// <summary>
    ///     Render one layer, or null when this level cannot produce it. Callers must
    ///     treat null as "nothing to show", never as an error.
    /// </summary>
    Level2DRender? Render(Level2dLayer layer);
}
