namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSceneFrameAction(
    int Order,
    ThawGraphNodeBinding Binding,
    ThawGraphNodeBinding Target,
    int PropertyId,
    int RawAbsolute,
    int TrackIndex,
    ThawGraphNodeBinding Table,
    ThawGraphNodeBinding Bank,
    ThawGraphNodeBinding FrameTable,
    ThawGraphNodeBinding Image,
    int InitialFrameIndex);
