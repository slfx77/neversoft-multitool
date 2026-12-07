using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Carries a PS1 coplanar overlay layer into a packet scene.</summary>
/// <remarks>
///     The PS1 draws an overlay after the surface it lies on, through its ordering table. A depth-tested
///     route needs the two apart: an overlay mesh keeps its authored corners and its node moves by the
///     declared mesh-local separation, as the portable preview and the Nintendo 64 native scene place it.
/// </remarks>
internal static class PsxPacketOverlay
{
    /// <summary>Checks that a mesh is either ordinary geometry or one overlay layer with one placement.</summary>
    /// <param name="mesh">An emitted mesh with at least one primitive.</param>
    /// <returns>A capability reason, or null when the mesh has no overlay declaration or one complete declaration.</returns>
    internal static string? SourceReason(ModelMesh mesh)
    {
        var first = Declared(mesh.Primitives[0]);
        foreach (var primitive in mesh.Primitives)
        {
            if (primitive.NativeMetadata.OfType<MeshDrawOrderMetadata>().Count() > 1 || Declared(primitive) != first)
            {
                return "A PS1 mesh combining overlay layers with other geometry cannot take one layer placement.";
            }
        }
        return first is null || (first.DrawIndex >= 0 && float.IsFinite(first.BlendOffsetX) &&
                                 float.IsFinite(first.BlendOffsetY) && float.IsFinite(first.BlendOffsetZ))
            ? null
            : "A PS1 overlay layer requires a draw rank and a finite separation.";
    }

    /// <summary>Reads each mesh's layer separation after <see cref="SourceReason" /> has accepted every mesh.</summary>
    /// <param name="document">The emitted document.</param>
    /// <param name="token">Cancels between meshes.</param>
    /// <returns>One mesh-local vector per mesh, zero for ordinary geometry; null when no mesh is an overlay.</returns>
    internal static Vector3[]? Separations(ModelDocument document, CancellationToken token)
    {
        Vector3[]? separations = null;
        for (var index = 0; index < document.Meshes.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (Declared(document.Meshes[index].Primitives[0]) is { } layer)
            {
                separations ??= new Vector3[document.Meshes.Count];
                separations[index] = new Vector3(layer.BlendOffsetX, layer.BlendOffsetY, layer.BlendOffsetZ);
            }
        }
        return separations;
    }

    /// <summary>Moves an overlay mesh's node by its separation, before the node's own transform.</summary>
    /// <param name="node">The authored node transform.</param>
    /// <param name="separation">The mesh-local separation.</param>
    /// <returns>The node transform that places the layer.</returns>
    internal static Matrix4x4 Place(Matrix4x4 node, Vector3 separation) =>
        separation == Vector3.Zero ? node : Matrix4x4.CreateTranslation(separation) * node;

    private static MeshDrawOrderMetadata? Declared(ModelPrimitive primitive) =>
        primitive.NativeMetadata.OfType<MeshDrawOrderMetadata>().FirstOrDefault();
}
