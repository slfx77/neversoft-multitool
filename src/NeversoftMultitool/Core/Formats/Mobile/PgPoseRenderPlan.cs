namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed class PgPoseRenderPlan
{
    internal PgPoseRenderPlan(PgPoseRenderProfile profile, PgEvaluatedPose pose, PgPoseState state, PgPoseView bounds,
        PgPoseView view,
        PgPoseWorldBounds worldBounds, IReadOnlyList<PgPoseComponentSelection> components,
        IReadOnlyList<PgPoseDraw> draws)
    {
        Profile = profile;
        Pose = pose;
        State = state;
        Bounds = bounds;
        View = view;
        WorldBounds = worldBounds;
        Components = components;
        Draws = draws;
        var cells = new HashSet<PgBodyCell>(ReferenceEqualityComparer.Instance);
        foreach (var draw in draws)
        {
            if (cells.Add(draw.Cell))
            {
                RetainedCellPixels = checked(RetainedCellPixels + (long)draw.Cell.Width * draw.Cell.Height);
            }
        }

        RetainedCellBytes = checked(RetainedCellPixels * 4);
    }

    public PgPoseRenderProfile Profile { get; }
    public PgEvaluatedPose Pose { get; }
    public PgPoseState State { get; }
    public PgPoseView Bounds { get; }
    public PgPoseView View { get; }
    public PgPoseWorldBounds WorldBounds { get; }
    public IReadOnlyList<PgPoseComponentSelection> Components { get; }

    /// <summary>
    ///     Owned RGBA cell snapshots retained by this plan, counted once per referenced cell even when clipped out of
    ///     View.
    /// </summary>
    public long RetainedCellPixels { get; }

    public long RetainedCellBytes { get; }
    internal IReadOnlyList<PgPoseDraw> Draws { get; }
}
