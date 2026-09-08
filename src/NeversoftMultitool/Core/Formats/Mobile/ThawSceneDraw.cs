namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSceneDraw(
    ThawGraphNodeBinding Placement,
    string Kind,
    ThawSceneRectangle Destination,
    ThawGraphNodeBinding? Source,
    ThawSceneRectangle? SourceRectangle,
    IReadOnlyList<int>? Color);
