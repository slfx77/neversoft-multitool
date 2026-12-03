// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Projects the stored navigation triangles into the editable and preview model paths.</summary>
internal static class NavigationMeshModel
{
    internal static ModelDocument Read(MeshImportRequest request)
    {
        var token = request.CancellationToken;
        var source = QbNavigationMesh.Read(request.Source, token);
        if (source.Triangles.Length == 0)
        {
            throw new InvalidDataException("The navigation table contains no geometry.");
        }
        var scale = request.WorldzoneScale;
        if (!float.IsFinite(scale) || scale <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Navigation scale must be positive and finite.");
        }

        var mesh = new ModelMesh { Name = "Navigation" };
        mesh.Primitives.Add(BuildPrimitive(source, scale, token));
        var document = new ModelDocument
        {
            Name = request.OutputStem,
            SourceKind = ModelSourceKind.Navigation,
            PreserveVertexNormals = true
        };
        document.Materials.Add(new RenderMaterial
        {
            Name = mesh.Name,
            BaseColor = new Vector4(0.28f, 0.64f, 0.69f, 1f),
            DoubleSided = true,
            Unlit = true
        });
        ModelDocumentGeometryAdapter.AddMeshNode(document, mesh.Name, mesh);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        return document;
    }

    private static ModelPrimitive BuildPrimitive(QbNavigationMesh source, float scale, CancellationToken token)
    {
        var positions = source.Positions;
        var indices = new int[source.Triangles.Length * 3];
        var normals = new Vector3[positions.Length];
        for (var index = 0; index < source.Triangles.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var triangle = source.Triangles[index];
            indices[index * 3] = triangle.A;
            indices[index * 3 + 1] = triangle.B;
            indices[index * 3 + 2] = triangle.C;
            var normal = Vector3.Cross(positions[triangle.B] - positions[triangle.A],
                positions[triangle.C] - positions[triangle.A]);
            normals[triangle.A] += normal;
            normals[triangle.B] += normal;
            normals[triangle.C] += normal;
        }

        var vertices = new ModelVertex[positions.Length];
        for (var index = 0; index < positions.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var position = positions[index] * scale;
            var length = normals[index].Length();
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) ||
                !float.IsFinite(length))
            {
                throw new InvalidDataException("The navigation geometry exceeds the model's finite coordinate range.");
            }
            // Authored collinear triangles retain their indices and contribute zero to the preview normal.
            var normal = length > 0f ? normals[index] / length : Vector3.UnitY;
            vertices[index] = new ModelVertex(position, normal, Vector4.One, Vector2.Zero);
        }
        return new ModelPrimitive { Name = "Navigation", MaterialIndex = 0, Vertices = vertices, Indices = indices };
    }

    internal static SharedDocument CreateScene(ModelDocument document, string sourceIdentity, CancellationToken token)
    {
        var mesh = document.Meshes[0];
        var primitive = mesh.Primitives[0];
        var material = document.Materials[0];
        var scene = new SharedDocument(QbNavigationMesh.DisplayFormat, document.Name, NeutralSceneCopy.Scenes(document),
            [new SceneNode(mesh.Name, Matrix4x4.Identity, meshIndex: 0)],
            [new SceneMesh(mesh.Name, [new ScenePrimitive(primitive.Name,
                NeutralSceneCopy.Vertices(primitive, 0, null, token), primitive.Indices, materialIndex: 0)])],
            [new SceneMaterial(material.Name, material.BaseColor, null, SceneAlphaMode.Opaque,
                material.AlphaCutoff, material.DoubleSided, material.Unlit)],
            [], [], sourceIdentity: sourceIdentity);
        SceneValidation.Validate(scene, token);
        return scene;
    }
}
