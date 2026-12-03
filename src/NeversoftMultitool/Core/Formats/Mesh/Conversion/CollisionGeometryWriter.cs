using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     COL collision scenes: grayscale-intensity vertex colours per object.
/// </summary>
internal static class CollisionGeometryWriter
{
    internal const string OverlayName = "collision_overlay";
    internal static Vector4 OverlayColor => new(1f, 0.28f, 0.04f, 0.38f);

    public static void PopulateCollision(
        ModelDocument document,
        ColScene scene,
        bool asOverlay = false,
        float positionScale = 1f,
        CancellationToken cancellationToken = default)
    {
        if (!float.IsFinite(positionScale) || positionScale <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(positionScale));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var materialIndex = document.Materials.Count;
        var name = asOverlay ? OverlayName : "collision";
        var mesh = new ModelMesh { Name = name };
        var vertices = new List<ModelVertex>();
        var indices = new List<int>();
        var faceOrdinal = 0;

        foreach (var obj in scene.Objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var face in obj.Faces)
            {
                if ((faceOrdinal++ & 0xFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (face.V0 >= obj.Vertices.Length ||
                    face.V1 >= obj.Vertices.Length ||
                    face.V2 >= obj.Vertices.Length)
                {
                    continue;
                }

                ModelDocumentGeometryAdapter.AddTriangle(
                    vertices,
                    indices,
                    MakeCollisionVertex(obj, face.V0, asOverlay, positionScale),
                    MakeCollisionVertex(obj, face.V1, asOverlay, positionScale),
                    MakeCollisionVertex(obj, face.V2, asOverlay, positionScale));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        document.Materials.Add(new RenderMaterial
        {
            Name = name,
            BaseColor = asOverlay ? OverlayColor : new Vector4(0.7f, 0.7f, 0.7f, 1f),
            AlphaMode = asOverlay ? ModelAlphaMode.Blend : ModelAlphaMode.Opaque,
            DoubleSided = true,
            Unlit = true
        });

        ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, materialIndex, vertices, indices);
        ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
    }

    private static ModelVertex MakeCollisionVertex(
        ColObject obj,
        int index,
        bool asOverlay,
        float positionScale)
    {
        var position = obj.Vertices[index] * positionScale;
        if (asOverlay)
        {
            return new ModelVertex(
                position,
                Vector3.UnitY,
                Vector4.One,
                Vector2.Zero);
        }

        var colorOffset = index * 4;
        if (colorOffset >= 0 && colorOffset + 3 < obj.VertexColorsRgba.Length)
        {
            var rgba = obj.VertexColorsRgba;
            return new ModelVertex(
                position,
                Vector3.UnitY,
                new Vector4(
                    rgba[colorOffset] / 255f,
                    rgba[colorOffset + 1] / 255f,
                    rgba[colorOffset + 2] / 255f,
                    rgba[colorOffset + 3] / 255f),
                Vector2.Zero);
        }

        var intensity = index < obj.Intensities.Length ? obj.Intensities[index] / 255f : 1f;
        return new ModelVertex(
            position,
            Vector3.UnitY,
            new Vector4(intensity, intensity, intensity, 1f),
            Vector2.Zero);
    }
}
