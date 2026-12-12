using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>Shared readings of an exported GBA level document.</summary>
internal static class GbaLevels
{
    /// <summary>
    ///     Triangles belonging to the level SURFACE — everything except the entity
    ///     marker layer and the rail layer. The pinned per-level counts mean "how
    ///     much level is there", so they must not move when a layer is added beside it.
    /// </summary>
    public static int SurfaceTriangles(ModelDocument document)
    {
        return document.Meshes
            .Where(m => !IsEntityLayer(m) && !IsRailLayer(m) && !IsObjectLayer(m))
            .SelectMany(m => m.Primitives)
            .Sum(p => p.TriangleCount);
    }

    /// <summary>Triangles in the entity marker layer.</summary>
    public static int MarkerTriangles(ModelDocument document)
    {
        return document.Meshes.Where(IsEntityLayer).SelectMany(m => m.Primitives).Sum(p => p.TriangleCount);
    }

    /// <summary>Triangles in the rail layer.</summary>
    public static int RailTriangles(ModelDocument document)
    {
        return document.Meshes.Where(IsRailLayer).SelectMany(m => m.Primitives).Sum(p => p.TriangleCount);
    }

    private static bool IsEntityLayer(ModelMesh mesh)
    {
        return mesh.Name.StartsWith("entity__", StringComparison.Ordinal);
    }

    private static bool IsRailLayer(ModelMesh mesh)
    {
        return mesh.Name.StartsWith("rails__", StringComparison.Ordinal);
    }

    /// <summary>Triangles in the later carts' level-object marker layer.</summary>
    public static int ObjectMarkerTriangles(ModelDocument document) =>
        document.Meshes.Where(IsObjectLayer).SelectMany(m => m.Primitives).Sum(p => p.TriangleCount);

    private static bool IsObjectLayer(ModelMesh mesh) =>
        (mesh.Name ?? string.Empty).StartsWith("object__", StringComparison.Ordinal);

    /// <summary>The visibility group with this id.</summary>
    public static ModelVisibilityGroup Group(ModelDocument document, string id)
    {
        return Assert.Single(document.VisibilityGroups, g => g.Id == id);
    }
}