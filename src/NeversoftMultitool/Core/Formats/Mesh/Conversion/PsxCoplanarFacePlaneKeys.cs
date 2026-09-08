namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The primary candidate triangle's production bucket plus, for a quad,
///     the second source triangle's independently measured bucket. Both keys
///     participate in opaque candidate discovery; when a secondary key admits
///     a warped quad, its own rendered triangle must establish shared area.
///     Opaque discovery uses writer-equivalent points, including resolved
///     sprite corners; the separately calibrated transparent-layer collector
///     continues to use its legacy raw candidates.
/// </summary>
internal readonly record struct PsxCoplanarFacePlaneKeys(
    PsxCoplanarPlaneKey Primary,
    PsxCoplanarPlaneKey? Secondary);
