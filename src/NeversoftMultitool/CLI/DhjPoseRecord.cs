namespace NeversoftMultitool.CLI;

internal sealed record DhjPoseRecord(
    int Order,
    long Tick,
    int Frame,
    string Glb,
    string GlbSha256,
    uint PatternMask,
    int SubmittedTriangles,
    int SavedTriangles,
    IReadOnlyList<DhjOmittedTriangle> OmittedCoincidentTriangles);
