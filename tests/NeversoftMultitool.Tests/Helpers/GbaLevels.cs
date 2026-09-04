using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>Shared readings of an exported GBA level document.</summary>
internal static class GbaLevels
{
    /// <summary>
    ///     Triangles belonging to the level SURFACE — everything except the entity
    ///     marker layer. The pinned per-level counts mean "how much level is there",
    ///     so they must not move when an annotation layer is added beside it.
    /// </summary>
    public static int SurfaceTriangles(ModelDocument document) =>
        document.Meshes
            .Where(m => !(m.Name ?? string.Empty).StartsWith("entity__", StringComparison.Ordinal))
            .SelectMany(m => m.Primitives)
            .Sum(p => p.TriangleCount);

    /// <summary>Triangles in the entity marker layer.</summary>
    public static int MarkerTriangles(ModelDocument document) =>
        document.TriangleCount - SurfaceTriangles(document);

    /// <summary>The visibility group with this id.</summary>
    public static ModelVisibilityGroup Group(ModelDocument document, string id) =>
        Assert.Single(document.VisibilityGroups.Where(g => g.Id == id));
}
