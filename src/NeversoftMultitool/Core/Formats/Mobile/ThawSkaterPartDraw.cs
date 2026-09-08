namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSkaterPartDraw(
    int PartIndex,
    ThawGraphNodeBinding Bank,
    ThawGraphNodeBinding FrameTable,
    ThawGraphNodeBinding Image,
    ThawGraphNodeBinding Action,
    int TrackIndex,
    int KeyIndex,
    int NextKeyIndex,
    int SampledValue,
    int FixedPointValue,
    int FrameIndex,
    ThawSceneRectangle SourceRectangle,
    ThawSceneRectangle Destination,
    int LogicalWidth,
    int LogicalHeight);
