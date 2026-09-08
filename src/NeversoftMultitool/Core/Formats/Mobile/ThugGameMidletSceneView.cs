using System.Text.Json.Serialization;

namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record ThugGameMidletSceneView(
    int LevelIndex,
    int CanvasWidth,
    int CanvasHeight,
    int CameraX,
    int VerticalShift,
    int PlayerInstanceIndex,
    int AdjacencyIndex,
    int AnimationIndex,
    int SpriteIndex,
    IReadOnlyList<int> CandidateOrder,
    IReadOnlyList<int> HiddenInitialAlternates,
    IReadOnlyList<ThugGameMidletViewDraw> VisibleDraws,
    [property: JsonIgnore] byte[] Pixels)
{
    public int Width => CanvasWidth;
    public int Height => CanvasHeight - 80;
    public int ClipTop => 40;
    public int ClipBottom => CanvasHeight - 40;

    public string Snapshot =>
        "Authored initial spawn; reset animation 3; initial career goal-state bytes; authored car positions; zero elapsed time and parallax phase. Canvas HUD margins are cropped. Full gameplay/collision/camera history is not simulated; no FPS is assigned.";
}
