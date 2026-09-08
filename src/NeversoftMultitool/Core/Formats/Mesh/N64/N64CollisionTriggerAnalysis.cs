namespace NeversoftMultitool.Core.Formats.Mesh.N64;

internal readonly record struct N64CollisionTriggerAnalysis(
    int ParticipatingTriangles,
    int RenderableTriangles,
    int RawFlagGroups);
