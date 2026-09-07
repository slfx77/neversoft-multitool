using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Explicit skeleton that authored selected SKA tracks. The source is fully
///     consumed at selection time so GUI state does not retain an archive handle.
/// </summary>
internal sealed record SkaAnimationSourceRig(
    string SourceDisplayName,
    Ps2Skeleton Skeleton,
    string? SourceEntryName = null,
    bool IsExactLaterXen = false,
    bool IsExactLaterPs3 = false)
{
    public int BoneCount => Skeleton.Bones.Length;

    public static SkaAnimationSourceRig Load(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var data = source.ReadBytes();
        return new SkaAnimationSourceRig(
            source.DisplayName,
            SkeletonAssetLoader.Parse(source.EntryName, data),
            source.EntryName,
            SkeletonAssetLoader.IsExactLaterXenMeshSkeleton(source.EntryName, data),
            SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton(source.EntryName, data));
    }
}

/// <summary>
///     Immutable binding decision shared by discovery filtering and final model
///     construction. Null source rig preserves the historical same-rig index path.
/// </summary>
internal sealed record SkaAnimationBindingPlan(
    int ExpectedTrackCount,
    SkaQbKeyBoneMap? BoneMap)
{
    public static SkaAnimationBindingPlan Create(
        Ps2Skeleton target,
        SkaAnimationSourceRig? sourceRig)
    {
        ArgumentNullException.ThrowIfNull(target);

        return sourceRig == null
            ? new SkaAnimationBindingPlan(target.Bones.Length, null)
            : new SkaAnimationBindingPlan(
                sourceRig.BoneCount,
                SkaQbKeyBoneMap.Create(sourceRig.Skeleton, target));
    }

    public bool MatchesTrackCount(int? trackCount) =>
        !trackCount.HasValue || trackCount.Value == ExpectedTrackCount;
}

/// <summary>
///     Strict target-domain gate for SKA animation controls. Legacy PS2 scenes
///     retain their established route; a native next-generation skin joins it
///     only when scan facts and the retained mesh-rig selection agree on one
///     exact platform domain. Later targets additionally require an exact,
///     platform-matched animation source rig and complete QbKey map.
/// </summary>
internal enum SkaCharacterAnimationTargetDomain
{
    None,
    ThawXen,
    LaterXen,
    LaterPs3
}

internal static class SkaCharacterAnimationPolicy
{
    public static SkaCharacterAnimationTargetDomain ResolveExactXbxTarget(
        bool isThawXenSkin,
        bool isLaterXenSkin,
        bool isLaterPs3Skin,
        string? selectedSkeletonSourceName,
        bool selectedSkeletonIsExactThawXen,
        bool selectedSkeletonIsExactLaterXen,
        bool selectedSkeletonIsExactLaterPs3)
    {
        var isXenName = selectedSkeletonSourceName?.EndsWith(
            ".ske.xen", StringComparison.OrdinalIgnoreCase) == true;
        var isPs3Name = selectedSkeletonSourceName?.EndsWith(
            ".ske.ps3", StringComparison.OrdinalIgnoreCase) == true;

        if (isThawXenSkin && !isLaterXenSkin && !isLaterPs3Skin
            && selectedSkeletonIsExactThawXen
            && !selectedSkeletonIsExactLaterXen
            && !selectedSkeletonIsExactLaterPs3
            && isXenName)
        {
            return SkaCharacterAnimationTargetDomain.ThawXen;
        }

        if (isLaterXenSkin && !isThawXenSkin && !isLaterPs3Skin
            && selectedSkeletonIsExactLaterXen
            && !selectedSkeletonIsExactThawXen
            && !selectedSkeletonIsExactLaterPs3
            && isXenName)
        {
            return SkaCharacterAnimationTargetDomain.LaterXen;
        }

        if (isLaterPs3Skin && !isThawXenSkin && !isLaterXenSkin
            && selectedSkeletonIsExactLaterPs3
            && !selectedSkeletonIsExactThawXen
            && !selectedSkeletonIsExactLaterXen
            && isPs3Name)
        {
            return SkaCharacterAnimationTargetDomain.LaterPs3;
        }

        return SkaCharacterAnimationTargetDomain.None;
    }

    public static bool HasExactThawXenTarget(
        bool isThawXenSkin,
        string? selectedSkeletonSourceName,
        bool selectedSkeletonIsExactThawXen) =>
        ResolveExactXbxTarget(
            isThawXenSkin,
            isLaterXenSkin: false,
            isLaterPs3Skin: false,
            selectedSkeletonSourceName: selectedSkeletonSourceName,
            selectedSkeletonIsExactThawXen: selectedSkeletonIsExactThawXen,
            selectedSkeletonIsExactLaterXen: false,
            selectedSkeletonIsExactLaterPs3: false)
        == SkaCharacterAnimationTargetDomain.ThawXen;

    public static bool RequiresExactLaterSourceRig(
        SkaCharacterAnimationTargetDomain target) =>
        target is SkaCharacterAnimationTargetDomain.LaterXen
            or SkaCharacterAnimationTargetDomain.LaterPs3;

    public static bool HasCompatibleExactLaterSourceRig(
        SkaCharacterAnimationTargetDomain target,
        SkaAnimationSourceRig? sourceRig) =>
        target switch
        {
            SkaCharacterAnimationTargetDomain.LaterXen =>
                sourceRig is { IsExactLaterXen: true, IsExactLaterPs3: false }
                && sourceRig.SourceEntryName?.EndsWith(
                    ".ske.xen", StringComparison.OrdinalIgnoreCase) == true,
            SkaCharacterAnimationTargetDomain.LaterPs3 =>
                sourceRig is { IsExactLaterXen: false, IsExactLaterPs3: true }
                && sourceRig.SourceEntryName?.EndsWith(
                    ".ske.ps3", StringComparison.OrdinalIgnoreCase) == true,
            _ => true
        };

    public static bool SupportsSourceRig(
        bool isPs2SceneCharacter,
        bool hasExactXbxTarget) =>
        isPs2SceneCharacter || hasExactXbxTarget;
}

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
