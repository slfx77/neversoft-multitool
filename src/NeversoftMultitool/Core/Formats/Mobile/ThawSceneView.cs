using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThawSceneView(
    ThawGraphNodeBinding Root,
    ThawSceneRectangle Viewport,
    IReadOnlyList<ThawScenePlacement> Placements,
    IReadOnlyList<ThawSceneDraw> Draws,
    [property: JsonIgnore] byte[] Pixels);
