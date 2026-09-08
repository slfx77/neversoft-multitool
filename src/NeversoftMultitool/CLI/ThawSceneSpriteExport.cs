using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record ThawSceneSpriteExport(
    ThawGraphNodeBinding Binding,
    ThawGraphNodeBinding Table,
    ThawGraphNodeBinding Image,
    IReadOnlyList<ThawSceneFrameExport> Frames);
