namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Pure operation-state projection used by the WinUI animation panel. All
///     source-changing controls are disabled together while an operation owns
///     the panel, then recomputed from durable state when that operation ends.
/// </summary>
internal readonly record struct AnimationPanelOperationControlState(
    bool AddExternalSourcesEnabled,
    bool ChooseSourceRigEnabled,
    bool ChooseArchiveSourceRigEnabled,
    bool ClearSourceRigEnabled)
{
    /// <summary>Requires a resolved target before a discovered clip can replace the static model preview.</summary>
    /// <param name="targetElementCount">The resolved target bone, morph-vertex or matrix count; null means unavailable.</param>
    /// <param name="hasRequiredSourceRig">Whether any format-required explicit animation-source rig is present.</param>
    /// <returns>True only when both target and required source rig are available; unknown clip counts remain discoverable.</returns>
    public static bool CanPreviewAnimation(int? targetElementCount, bool hasRequiredSourceRig) =>
        targetElementCount is > 0 && hasRequiredSourceRig;

    /// <summary>Computes which source controls are available for the current character and operation.</summary>
    /// <param name="isEmbeddedOnlyCharacter">
    ///     A character whose clips live only inside its own source (N64 bundles,
    ///     GBA characters). External animation sources cannot apply to it, so the
    ///     add-folder/add-archive controls stay disabled.
    /// </param>
    public static AnimationPanelOperationControlState Create(
        bool characterReady,
        bool isEmbeddedOnlyCharacter,
        bool supportsSourceRig,
        bool targetSkeletonKnown,
        bool sourceRigSelected,
        bool operationActive)
    {
        var idleReady = characterReady && !operationActive;
        var canChooseRig = idleReady && supportsSourceRig && targetSkeletonKnown;
        return new AnimationPanelOperationControlState(
            idleReady && !isEmbeddedOnlyCharacter,
            canChooseRig,
            canChooseRig,
            idleReady && supportsSourceRig && sourceRigSelected);
    }
}
