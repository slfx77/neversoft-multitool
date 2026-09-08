namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
///     RawEnabled retains the historical graph field spelling; the native byte selects absolute (nonzero) or relative
///     (zero) property mode.
/// </summary>
public sealed record ThawAnimationAction(
    ThawGraphNodeBinding Binding,
    ThawGraphNodeBinding? Target,
    short? TargetType,
    int PropertyId,
    int RawEnabled,
    int TrackIndex,
    ThawGraphNodeBinding Table);
