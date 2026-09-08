namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed class P8PoseRenderPlan
{
    internal P8PoseRenderPlan(P8EvaluatedPose pose, P8PoseRenderRequest request, P8PoseRenderView bounds,
        P8PoseRenderView view,
        IReadOnlyList<P8PoseComponentSelection> components, IReadOnlyList<P8PoseDraw> draws)
    {
        Pose = pose;
        Request = request;
        Bounds = bounds;
        View = view;
        Components = components;
        Draws = draws;
    }

    public P8EvaluatedPose Pose { get; }
    public P8PoseRenderRequest Request { get; }
    public P8PoseRenderView Bounds { get; }
    public P8PoseRenderView View { get; }
    public IReadOnlyList<P8PoseComponentSelection> Components { get; }
    internal IReadOnlyList<P8PoseDraw> Draws { get; }
}
