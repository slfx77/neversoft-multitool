namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSkaterPart(
    int Index,
    ThawGraphNodeBinding Bank,
    ThawGraphNodeBinding FrameTable,
    ThawGraphNodeBinding Image,
    ThawGraphNodeBinding Action,
    int TrackIndex,
    int PositiveDirectionFrameOffset);
