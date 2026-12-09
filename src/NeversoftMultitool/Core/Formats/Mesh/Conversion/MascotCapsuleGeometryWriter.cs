using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Static MBAC model geometry in original local-model coordinates.</summary>
public static class MascotCapsuleGeometryWriter
{
    public static ModelDocument BuildDocument(MascotCapsuleModel model, string name,
        MascotCapsuleTexture? texture = null, uint patternMask = 0, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return BuildTransformedDocument(model, name, model.BuildStaticBoneTransforms(), texture, patternMask, token);
    }

    /// <summary>One source-frame pose; no source-frame-to-seconds or track transform is inferred.</summary>
    public static ModelDocument BuildPosedDocument(MascotCapsuleModel model, MascotCapsuleActionTable actions,
        int actionIndex, double frame, string name, MascotCapsuleTexture? texture = null,
        uint initialPatternMask = 0, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var matrices = model.BuildPosedBoneTransforms(actions.Evaluate(actionIndex, frame));
        return BuildTransformedDocument(model, name, matrices, texture,
            actions.PatternAt(actionIndex, frame, initialPatternMask), token);
    }

    /// <summary>Reads geometry in joint space and retains the original source point for each split material corner.</summary>
    internal static (ModelDocument Geometry, List<int[]> SourcePoints) BuildJointLocalGeometry(
        MascotCapsuleModel model, string name, MascotCapsuleTexture texture, CancellationToken token)
    {
        var points = new List<int[]>();
        var geometry = BuildTransformedDocument(model, name, [], texture, 0, token, points);
        return (geometry, points);
    }

    private static ModelDocument BuildTransformedDocument(MascotCapsuleModel model, string name,
        ReadOnlySpan<Matrix4x4> matrices, MascotCapsuleTexture? texture, uint patternMask, CancellationToken token,
        List<int[]>? sourcePoints = null)
    {
        var document = new ModelDocument { Name = name, PreserveVertexNormals = model.Normals.Length > 0 };
        var positions = new Vector3[model.Vertices.Length];
        var normals = new Vector3[model.Normals.Length];
        for (var i = 0; i < model.Bones.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var bone = model.Bones[i];
            var transform = matrices.IsEmpty ? Matrix4x4.Identity : matrices[i];
            for (var vertex = bone.VertexStart; vertex < bone.VertexStart + bone.VertexCount; vertex++)
            {
                positions[vertex] = Vector3.Transform(model.Vertices[vertex].ToVector3(), transform);
                if (!Finite(positions[vertex]))
                {
                    throw new InvalidDataException("Nonfinite MBAC static vertex transform");
                }

                if (normals.Length > 0)
                {
                    normals[vertex] =
                        Normalize(Vector3.TransformNormal(model.Normals[vertex].ToVector3(), transform));
                }
            }
        }

        var textureIndices = new Dictionary<bool, int>();
        foreach (var group in model.Polygons.Where(polygon => IsPatternVisible(polygon.PatternIndex, patternMask))
                     .GroupBy(polygon => (polygon.PatternIndex, polygon.Material)))
        {
            token.ThrowIfCancellationRequested();
            var materialFlags = group.Key.Material;
            var keyed = (materialFlags & 1) != 0;
            int? textureIndex = null;
            if (texture != null)
            {
                if (!textureIndices.TryGetValue(keyed, out var index))
                {
                    index = document.Textures.Count;
                    document.Textures.Add(new ModelTexture
                    {
                        Name = keyed ? "texture_index0_keyed" : "texture_opaque",
                        PngBytes = ImageWriter.WritePngToMemory(texture.Width, texture.Height,
                            texture.DecodeRgba(keyed, token)),
                        WrapU = ModelTextureWrap.ClampToEdge,
                        WrapV = ModelTextureWrap.ClampToEdge,
                        NearestFilter = true
                    });
                    textureIndices.Add(keyed, index);
                }

                textureIndex = index;
            }

            var material = new RenderMaterial
            {
                Name = $"mbac_flags_{materialFlags:X4}",
                TextureIndex = textureIndex,
                DoubleSided = (materialFlags & 16) != 0,
                // Generic glTF lighting cannot encode a Mascot Light/Effect3D
                // setup; flags remain exact in the source manifest.
                Unlit = (materialFlags & 32) == 0,
                AlphaMode = keyed && texture != null ? ModelAlphaMode.Mask : ModelAlphaMode.Opaque
            };
            var blend = materialFlags & 6;
            if (blend != 0)
            {
                // Portable preview policy. Add/subtract cannot be represented
                // by core glTF; all original flags remain in the manifest.
                material.AlphaMode = ModelAlphaMode.Blend;
                material.BaseColor = new Vector4(1, 1, 1, blend == 2 ? 0.5f : 1f);
            }

            var materialIndex = document.Materials.Count;
            document.Materials.Add(material);
            var vertices = new List<ModelVertex>();
            var indices = new List<int>();
            var points = sourcePoints is null ? null : new List<int>();
            foreach (var polygon in group)
            {
                var normal = normals.Length == 0
                    ? Normalize(Vector3.Cross(
                        positions[polygon.Indices[1]] - positions[polygon.Indices[0]],
                        positions[polygon.Indices[2]] - positions[polygon.Indices[0]]))
                    : Vector3.Zero;
                var start = vertices.Count;
                for (var corner = 0; corner < polygon.Indices.Length; corner++)
                {
                    var vertex = polygon.Indices[corner];
                    points?.Add(vertex);
                    var uv = polygon.Uv[corner];
                    vertices.Add(new ModelVertex(positions[vertex], normals.Length > 0 ? normals[vertex] : normal,
                        Vector4.One,
                        new Vector2(uv.U / (float)(texture?.Width ?? 1), uv.V / (float)(texture?.Height ?? 1))));
                }

                indices.AddRange([start, start + 1, start + 2]);
                if (polygon.Indices.Length == 4)
                {
                    indices.AddRange([start + 2, start + 1, start + 3]);
                }
            }

            var mesh = new ModelMesh { Name = $"pattern_{group.Key.PatternIndex:D2}_flags_{materialFlags:X4}" };
            mesh.Primitives.Add(new ModelPrimitive
            {
                Name = mesh.Name,
                Vertices = vertices.ToArray(),
                Indices = indices.ToArray(),
                HasGeneratedFaceNormals = normals.Length == 0,
                MaterialIndex = materialIndex
            });
            ModelDocumentGeometryAdapter.AddMeshNode(document, mesh.Name, mesh);
            if (points is not null)
            {
                sourcePoints!.Add(points.ToArray());
            }
            document.TriangleCount += indices.Count / 3;
        }

        return document;
    }

    public static bool IsPatternVisible(int index, uint mask)
    {
        return index == 0 || ((mask >> index) & 1) != 0;
    }

    private static bool Finite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static Vector3 Normalize(Vector3 value)
    {
        return Finite(value) && value.LengthSquared() > 0
            ? Vector3.Normalize(value)
            : Vector3.UnitZ;
    }
}
