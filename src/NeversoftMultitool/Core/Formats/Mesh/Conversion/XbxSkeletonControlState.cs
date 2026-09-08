namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Pure projection for the WinUI mesh-skeleton controls. Keeping the state
///     rule outside WinUI makes supersession/visibility behavior testable on the
///     cross-platform test target.
/// </summary>
internal readonly record struct XbxSkeletonControlState(
    bool Visible,
    bool ChooseEnabled,
    bool ClearEnabled)
{
    public static XbxSkeletonControlState Create(
        bool eligibleEntrySelected,
        bool skeletonSelected,
        bool operationActive)
    {
        var idleEligible = eligibleEntrySelected && !operationActive;
        return new XbxSkeletonControlState(
            eligibleEntrySelected,
            idleEligible,
            idleEligible && skeletonSelected);
    }
}
