namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed class PgSceneRenderPlan
{
    internal PgSceneRenderPlan(PgSceneRenderProfile profile, PgSceneCamera camera, int area,
        List<PgSceneDrawCall> calls, long rasterWork)
    {
        Profile = profile;
        Camera = camera;
        Area = area;
        Calls = calls.AsReadOnly();
        RasterWork = rasterWork;
    }

    public PgSceneRenderProfile Profile { get; }
    public PgSceneCamera Camera { get; }
    public int Area { get; }
    public IReadOnlyList<PgSceneDrawCall> Calls { get; }
    public long RasterWork { get; }
}
