namespace NeversoftMultitool.Core.Formats.Animation;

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
