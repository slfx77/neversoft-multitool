namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Why a same-plane pair compared by
///     <see cref="PsxCoplanarOverlayDetector" /> did not produce an overlay.
///     Successful comparisons use a null reason and name their selected
///     overlay in <see cref="PsxCoplanarPairDiagnostic.Overlay" />.
/// </summary>
internal enum PsxCoplanarPairDeclineReason
{
    BackToBackSingleSided,
    SameTextureExactTwin,
    SameTextureWithoutBoundsOverlap,
    SemiTransparentMember,
    SmallerFaceHasInsufficientSharedArea,
    NearEqualWithoutBoundsOverlap,
    NearEqualHasInsufficientSharedArea
}
