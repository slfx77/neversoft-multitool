namespace NeversoftMultitool.Core.Formats.Animation;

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
        bool selectedSkeletonIsExactThawXen)
    {
        return ResolveExactXbxTarget(
                   isThawXenSkin,
                   false,
                   false,
                   selectedSkeletonSourceName,
                   selectedSkeletonIsExactThawXen,
                   false,
                   false)
               == SkaCharacterAnimationTargetDomain.ThawXen;
    }

    public static bool RequiresExactLaterSourceRig(
        SkaCharacterAnimationTargetDomain target)
    {
        return target is SkaCharacterAnimationTargetDomain.LaterXen
            or SkaCharacterAnimationTargetDomain.LaterPs3;
    }

    public static bool HasCompatibleExactLaterSourceRig(
        SkaCharacterAnimationTargetDomain target,
        SkaAnimationSourceRig? sourceRig)
    {
        return target switch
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
    }

    public static bool SupportsSourceRig(
        bool isPs2SceneCharacter,
        bool hasExactXbxTarget)
    {
        return isPs2SceneCharacter || hasExactXbxTarget;
    }
}
