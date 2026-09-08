namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawScenePlacement(
    ThawGraphNodeBinding Binding,
    ThawGraphNodeBinding? Parent,
    int? ChildIndex,
    short Type,
    bool Visible,
    ThawSceneRectangle Rectangle,
    int TranslationX,
    int TranslationY,
    ThawSceneRectangle Clip);
