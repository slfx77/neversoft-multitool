// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Models;
using SceneDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Retains the original joint-local rider mesh, affine rest transforms and independently editable actions.</summary>
internal static class DhjRiderRig
{
    internal static SceneDocument Build(MascotCapsuleModel model, MascotCapsuleTexture texture,
        SceneAnimation animation, string name, string sourceIdentity, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (model.Normals.Length != model.Vertices.Length
            || model.Normals.Any(static normal => normal == default)
            || model.Polygons.Any(static polygon => polygon.PatternIndex != 0))
        {
            throw new InvalidDataException("A DHJ rider rig requires authored normals and one always-visible mesh.");
        }

        var (geometry, sourcePoints) = MascotCapsuleGeometryWriter.BuildJointLocalGeometry(model, name, texture, token);
        var pointJoints = new int[model.Vertices.Length];
        var joints = new int[model.Bones.Length];
        var children = new List<int>[model.Bones.Length];
        var roots = new List<int>();
        for (var index = 0; index < model.Bones.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var bone = model.Bones[index];
            var baseNode = 2 * index;
            Array.Fill(pointJoints, index, bone.VertexStart, bone.VertexCount);
            joints[index] = baseNode + 1;
            children[index] = [];
            if (bone.Parent < 0)
            {
                roots.Add(baseNode);
            }
            else
            {
                children[bone.Parent].Add(baseNode);
            }
        }

        var nodes = new List<SceneNode>(2 * model.Bones.Length + 1);
        var identity = new SceneTrs(Vector3.Zero, Quaternion.Identity, Vector3.One);
        for (var index = 0; index < model.Bones.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            // In row order the sampled action precedes the authored affine and then the parent joint.
            nodes.Add(new SceneNode($"Base {index:D2}", model.Bones[index].ToLocalTransform(), [joints[index]]));
            nodes.Add(new SceneNode($"Joint {index:D2}", identity, children[index]));
        }

        var primitives = BuildPrimitives(geometry, sourcePoints, pointJoints, token);
        var (images, samplers) = NeutralSceneCopy.ImagesAndSamplers(geometry, includeSamplers: true, token);
        var materials = geometry.Materials.Select(static material => new SceneMaterial(material.Name, material.BaseColor,
            material.TextureIndex is { } image ? new SceneTextureBinding(image, image) : null,
            NeutralSceneCopy.Alpha(material.AlphaMode), material.AlphaCutoff, material.DoubleSided, material.Unlit));

        // Joint-local vertices use the full sampled joint matrix. No bind inverse is present in the MBAC source.
        var skin = new SceneSkin(name, joints, [], roots.Count == 1 ? roots[0] : null,
            extrasJson: """{"mbacNormalTransform":"forward"}""")
        {
            BindMode = SceneSkinBindMode.JointLocalIdentity,
            NormalTransport = SceneSkinNormalTransport.ForwardLinear
        };
        roots.Add(nodes.Count);
        nodes.Add(new SceneNode(name, identity, meshIndex: 0, skinIndex: 0));
        var document = new SceneDocument("DHJ J2ME MBAC/MTRA", name, [new SceneDefinition(name, roots)], nodes,
            [new SceneMesh(name, primitives)], materials, images, samplers, [animation],
            sourceIdentity: sourceIdentity, skins: [skin]);
        SceneValidation.ValidateStructure(document, token);
        return document;
    }

    private static List<ScenePrimitive> BuildPrimitives(ModelDocument geometry, List<int[]> sourcePoints,
        int[] pointJoints, CancellationToken token)
    {
        var result = new List<ScenePrimitive>(geometry.Meshes.Count);
        for (var index = 0; index < geometry.Meshes.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var source = geometry.Meshes[index].Primitives[0];
            var points = sourcePoints[index];
            // MBAC stores clockwise triangles; converting the fronts here keeps joint and corner identity intact.
            var triangles = (int[])source.Indices.Clone();
            for (var corner = 0; corner < triangles.Length; corner += 3)
            {
                (triangles[corner + 1], triangles[corner + 2]) = (triangles[corner + 2], triangles[corner + 1]);
            }

            var influences = new SceneSkinInfluences(1, points.Select(point => pointJoints[point]),
                Enumerable.Repeat(1f, points.Length));
            result.Add(new ScenePrimitive(source.Name, NeutralSceneCopy.Vertices(source, 0, null, token), triangles,
                source.MaterialIndex, skinInfluences: influences)
            {
                PointIndices = new ScenePointIndices(pointJoints.Length, points, sourceDomainId: "MBAC"),
                NormalProvenance = new SceneNormalProvenance(SceneNormalProvenanceKind.Authored)
            });
        }

        return result;
    }
}
