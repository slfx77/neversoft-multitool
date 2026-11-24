using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Writes a DS collision world into a model document.
///     The surface is split by its raw surface word so a viewer can tell one terrain
///     from another, and each gameplay volume becomes its own mesh named by the id its
///     faces share. Both are the file's own triangles at the file's own positions —
///     nothing is generated.
///     <b>The edge network is not emitted.</b> It is a polyline, the document model
///     carries triangles only, and turning a segment into a ribbon would be inventing
///     geometry to look at rather than exporting what is there. It parses and is
///     available on <see cref="NdsCollisionFile.Edges" /> for a caller that wants it.
/// </summary>
public static class NdsCollisionWriter
{
    /// <summary>
    ///     Z-up to Y-up, the same basis the DS geometry writer applies, so a level's
    ///     collision lands on its render mesh rather than beside it.
    /// </summary>
    private static Vector3 ToGltf(Vector3 v)
    {
        return new Vector3(v.X, v.Z, -v.Y);
    }

    public static void Populate(ModelDocument document, NdsCollisionFile collision)
    {
        PopulateCore(document, collision, false, CancellationToken.None);
    }

    /// <summary>Bounds of the level's solid collision faces in the same coordinates as its visual mesh.</summary>
    internal static Bounds3? MeasureSurfaceBounds(NdsCollisionFile collision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var face in collision.Faces)
        {
            token.ThrowIfCancellationRequested();
            if (face.IsVolume) continue;
            var a = ToGltf(collision.Vertices[face.V0]);
            var b = ToGltf(collision.Vertices[face.V1]);
            var c = ToGltf(collision.Vertices[face.V2]);
            if (ModelDocumentGeometryAdapter.IsDegenerate(a, b, c)) continue;
            minimum = Vector3.Min(minimum, Vector3.Min(a, Vector3.Min(b, c)));
            maximum = Vector3.Max(maximum, Vector3.Max(a, Vector3.Max(b, c)));
        }
        return float.IsFinite(minimum.X) ? new Bounds3(minimum, maximum) : null;
    }

    /// <summary>
    ///     True when the parsed world owns at least one finite, non-degenerate
    ///     triangle that an overlay can draw. The parser has already proven every
    ///     index; this deliberately does not count the shipped corpus's 421
    ///     geometric degenerates (151 of which repeat an index) as usable geometry.
    /// </summary>
    internal static bool CanPopulateOverlay(
        NdsCollisionFile collision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collision);
        foreach (var face in collision.Faces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var a = ToGltf(collision.Vertices[face.V0]);
            var b = ToGltf(collision.Vertices[face.V1]);
            var c = ToGltf(collision.Vertices[face.V2]);
            if (!ModelDocumentGeometryAdapter.IsDegenerate(a, b, c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Appends the exact DS collision triangles as a translucent debug layer.
    ///     Ordinary standalone collision conversion remains on
    ///     <see cref="Populate" /> and keeps its historical materials and faces.
    /// </summary>
    internal static int PopulateOverlay(
        ModelDocument document,
        NdsCollisionFile collision,
        CancellationToken cancellationToken = default)
    {
        if (!CanPopulateOverlay(collision, cancellationToken))
        {
            return 0;
        }

        var before = document.Meshes
            .SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.TriangleCount);
        cancellationToken.ThrowIfCancellationRequested();
        PopulateCore(document, collision, true, cancellationToken);
        return document.TriangleCount - before;
    }

    private static void PopulateCore(
        ModelDocument document,
        NdsCollisionFile collision,
        bool asOverlay,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(collision);

        var surfaces = new Dictionary<ushort, List<NdsCollisionFace>>();
        var volumes = new Dictionary<int, List<NdsCollisionFace>>();
        foreach (var face in collision.Faces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<NdsCollisionFace> bucket;
            if (face.IsVolume)
            {
                if (!volumes.TryGetValue(face.VolumeId, out bucket!))
                {
                    bucket = [];
                    volumes.Add(face.VolumeId, bucket);
                }
            }
            else if (!surfaces.TryGetValue(face.Surface, out bucket!))
            {
                bucket = [];
                surfaces.Add(face.Surface, bucket);
            }

            bucket.Add(face);
        }

        foreach (var (surface, faces) in surfaces.OrderBy(s => s.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Emit(
                document,
                collision,
                faces,
                asOverlay ? $"collision_overlay_surface_{surface:x4}" : $"surface_{surface:x4}",
                true,
                asOverlay,
                cancellationToken);
        }

        // Volumes are triggers rather than ground, so they carry their own material and
        // read as translucent shells instead of competing with the surface they sit on.
        foreach (var (id, faces) in volumes.OrderBy(v => v.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Emit(
                document,
                collision,
                faces,
                asOverlay ? $"collision_overlay_volume_{id:D4}" : $"volume_{id:D4}",
                false,
                asOverlay,
                cancellationToken);
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    private static void Emit(
        ModelDocument document,
        NdsCollisionFile collision,
        List<NdsCollisionFace> faces,
        string name,
        bool isOpaqueSurface,
        bool asOverlay,
        CancellationToken cancellationToken)
    {
        var vertices = new List<ModelVertex>(faces.Count * 3);
        var indices = new List<int>(faces.Count * 3);
        foreach (var face in faces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var a = ToGltf(collision.Vertices[face.V0]);
            var b = ToGltf(collision.Vertices[face.V1]);
            var c = ToGltf(collision.Vertices[face.V2]);
            // Collision faces carry no normal, so one is derived per face — flat is
            // what a collision hull is, and a viewer needs something to shade with.
            var normal = Vector3.Cross(b - a, c - a);
            normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : Vector3.UnitY;
            var colour = isOpaqueSurface ? Vector4.One : new Vector4(1f, 0.35f, 0.15f, 0.45f);
            var va = new ModelVertex(a, normal, colour, Vector2.Zero);
            var vb = new ModelVertex(b, normal, colour, Vector2.Zero);
            var vc = new ModelVertex(c, normal, colour, Vector2.Zero);
            if (asOverlay)
            {
                ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, va, vb, vc);
            }
            else
            {
                // Preserve the standalone diagnostic route byte-for-byte, including
                // source-authored degenerates. Overlay preflight/emission omits them.
                foreach (var vertex in (ReadOnlySpan<ModelVertex>)[va, vb, vc])
                {
                    indices.Add(vertices.Count);
                    vertices.Add(vertex);
                }
            }
        }

        if (indices.Count == 0)
        {
            return;
        }

        var materialIndex = document.Materials.Count;
        document.Materials.Add(new RenderMaterial
        {
            Name = name,
            BaseColor = MaterialColour(isOpaqueSurface, asOverlay),
            AlphaMode = !asOverlay && isOpaqueSurface
                ? ModelAlphaMode.Opaque
                : ModelAlphaMode.Blend,
            DoubleSided = true,
            Unlit = true
        });

        var mesh = new ModelMesh { Name = name };
        ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, materialIndex, vertices, indices);
        ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
    }

    private static Vector4 MaterialColour(bool isOpaqueSurface, bool asOverlay)
    {
        if (asOverlay)
        {
            return isOpaqueSurface
                ? new Vector4(1f, 0.28f, 0.04f, 0.38f)
                : new Vector4(1f, 0.68f, 0.08f, 0.32f);
        }

        return isOpaqueSurface
            ? new Vector4(0.75f, 0.75f, 0.78f, 1f)
            : Vector4.One;
    }
}
