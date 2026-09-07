namespace NeversoftMultitool.Core.Formats.Mobile;

public enum PgBodyDrawMode { MidpRegions, NokiaCells, CachedCells, CachedSheet }
public sealed record PgPoseState(int ClipId, int Phase = 0, bool Mirror = false, int X = 0, int Y = 0, int CameraX = 0, int CameraY = 0);
public sealed record PgPoseRenderProfile(string SourceRevisionSha256, int NativeWidth, int NativeHeight, int CenterX, int CenterY,
    int Scale, int Bias, int Denominator, int FootCenterOffset, int Component10Y, int OtherY, PgBodyDrawMode Mode,
    IReadOnlyList<PgSceneSourceMethod> SourceMethods);
public sealed record PgPoseView(int X, int Y, int Width, int Height);
public sealed record PgPoseWorldBounds(int Left, int Top, int Right, int Bottom);
public sealed record PgPoseComponentSelection(int Component, int Part, IReadOnlyList<int> Direction, int Length, int Bend, int Extent,
    int Angle16, IReadOnlyList<int> World, IReadOnlyList<int> Center, int? Variant, int MetricError,
    int? Orientation, int? Cell, int? Turn, bool? VariantMirror, int? X, int? Y, int? Width, int? Height, int? Transform,
    int? NativeSheetX = null, int? NativeSheetWidth = null, int? NativeSheetHeight = null);
internal sealed record PgPoseDraw(int X, int Y, int Width, int Height, PgBodyCell Cell, int Turn, bool Mirror, int ZeroColor, bool ZeroTransparent);
public sealed class PgPoseRenderPlan
{
    internal PgPoseRenderPlan(PgPoseRenderProfile profile, PgEvaluatedPose pose, PgPoseState state, PgPoseView bounds, PgPoseView view,
        PgPoseWorldBounds worldBounds, IReadOnlyList<PgPoseComponentSelection> components, IReadOnlyList<PgPoseDraw> draws)
    {
        Profile = profile; Pose = pose; State = state; Bounds = bounds; View = view; WorldBounds = worldBounds; Components = components; Draws = draws;
        var cells = new HashSet<PgBodyCell>(ReferenceEqualityComparer.Instance);
        foreach (var draw in draws)
            if (cells.Add(draw.Cell)) RetainedCellPixels = checked(RetainedCellPixels + (long)draw.Cell.Width * draw.Cell.Height);
        RetainedCellBytes = checked(RetainedCellPixels * 4);
    }
    public PgPoseRenderProfile Profile { get; }
    public PgEvaluatedPose Pose { get; }
    public PgPoseState State { get; }
    public PgPoseView Bounds { get; }
    public PgPoseView View { get; }
    public PgPoseWorldBounds WorldBounds { get; }
    public IReadOnlyList<PgPoseComponentSelection> Components { get; }
    /// <summary>Owned RGBA cell snapshots retained by this plan, counted once per referenced cell even when clipped out of View.</summary>
    public long RetainedCellPixels { get; }
    public long RetainedCellBytes { get; }
    internal IReadOnlyList<PgPoseDraw> Draws { get; }
}
