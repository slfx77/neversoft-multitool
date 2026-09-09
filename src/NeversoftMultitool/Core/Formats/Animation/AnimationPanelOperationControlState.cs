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
