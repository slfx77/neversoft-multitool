namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Why a requested source-face pair never reached the production
///     classifier. These are intentionally separate from
///     <see cref="PsxCoplanarPairDeclineReason" />: no classification rule
///     declined the pair because <c>ClassifyPair</c> was never called.
/// </summary>
internal enum PsxCoplanarPairNotComparedReason
{
    SameFace,
    FirstFaceHasNoCandidate,
    SecondFaceHasNoCandidate,
    BothFacesHaveNoCandidate,
    DifferentPlaneBuckets
}
