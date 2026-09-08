namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The production detector's result for one requested pair. An accepted
///     comparison populates <paramref name="Overlay" />; a compared decline
///     populates <paramref name="DeclineReason" />; a pair production did not
///     compare populates <paramref name="NotComparedReason" />.
/// </summary>
internal readonly record struct PsxCoplanarPairDiagnostic(
    PsxFaceInstanceKey First,
    PsxFaceInstanceKey Second,
    PsxFaceInstanceKey? Overlay,
    PsxCoplanarPairDeclineReason? DeclineReason,
    PsxCoplanarPairNotComparedReason? NotComparedReason,
    PsxCoplanarFacePlaneKeys? FirstPlanes,
    PsxCoplanarFacePlaneKeys? SecondPlanes)
{
    /// <summary>
    ///     Absolute unquantised distance difference between the two triangle
    ///     planes that admitted this production comparison.
    /// </summary>
    internal float? AdmittedPlaneDistanceDelta { get; init; }

    internal bool? FirstAdmissionUsesPrimaryTriangle { get; init; }

    internal bool? SecondAdmissionUsesPrimaryTriangle { get; init; }

    internal float? SharedAreaFraction { get; init; }

    internal float? AdmittedTriangleSharedAreaFraction { get; init; }

    internal float? FirstArea { get; init; }

    internal float? SecondArea { get; init; }
}
