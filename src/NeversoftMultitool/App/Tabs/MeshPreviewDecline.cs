// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool;

/// <summary>Why the native PS2 level view (THAW WorldZone or RenderWare BSP raster) did not take a Levels row.</summary>
/// <remarks>
///     Kept on the preview result so the viewer can say it (<see cref="MeshPreviewRefusal" />) instead of the decline
///     reaching only the debugger. Rows the view does not cover (not a WorldZone or BSP, or a thumbnail's own read)
///     are <see cref="None" />: nothing was declined. No WinUI type is used, so tests link this file.
/// </remarks>
internal enum MeshPreviewDecline
{
    /// <summary>The native PS2 level view was not asked, or it took the row.</summary>
    None,

    /// <summary>Level objects are turned off while the row has a supported level-object companion.</summary>
    LevelObjectsHidden,

    /// <summary>The collision overlay is turned on while the row has a supported collision companion.</summary>
    CollisionOverlayShown,

    /// <summary>An explicit texture folder was given.</summary>
    ExplicitTexturePath,

    /// <summary>The prepared level has no geometry to frame.</summary>
    NoDrawableGeometry,

    /// <summary>The file could not be read; the detail is the reader's message.</summary>
    InputFailure,

    /// <summary>The RenderWare BSP route refused the level; the detail is its reason.</summary>
    RouteRefused
}
