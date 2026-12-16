// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Writes model-space triangles and the original attributes of each emitted corner.</summary>
internal static class XbxTriangleWriter
{
    internal static void Append(
        List<ModelVertex> vertices,
        List<int> indices,
        List<ModelBoneInfluences>? influences,
        XbxMesh mesh,
        float coordinateScale,
        bool reverseWinding, bool sourceBottomUpUv, bool textureAlphaOnly,
        Vector2[]? diffuseUvs, Vector2[]? sourceSecondary, List<Vector2>? secondaryUvs, List<int>? attributeCorners,
        bool? wiiMultiplyVertexAlpha = null, Vector3? tint = null)
    {
        foreach (var (i0, i1, i2) in XbxGeometryWriter.EnumerateTriangleIndices(mesh))
        {
            // PSPSDK sceGuFrontFace(GU_CW) writes GE 9B=1. glTF front faces
            // are CCW, and PSP decoding's (x,z,-y) basis has determinant +1.
            // Reverse after strip alternation, carrying every vertex channel
            // and skin influence with its corner. Never alter disabled draws.
            var source0 = mesh.Vertices[i0];
            var second = reverseWinding ? i2 : i1;
            var third = reverseWinding ? i1 : i2;
            var source1 = mesh.Vertices[second];
            var source2 = mesh.Vertices[third];
            if (ModelDocumentGeometryAdapter.IsDegenerate(
                    source0.Position,
                    source1.Position,
                    source2.Position))
            {
                continue;
            }

            if (secondaryUvs is not null && sourceSecondary is not null)
            {
                secondaryUvs.Add(ToModelUv(sourceSecondary[i0], sourceBottomUpUv));
                secondaryUvs.Add(ToModelUv(sourceSecondary[second], sourceBottomUpUv));
                secondaryUvs.Add(ToModelUv(sourceSecondary[third], sourceBottomUpUv));
            }
            var v0 = MakeXbxVertex(source0, coordinateScale, ToModelUv(diffuseUvs?[i0] ?? source0.TexCoord, sourceBottomUpUv), textureAlphaOnly, wiiMultiplyVertexAlpha, tint);
            var v1 = MakeXbxVertex(source1, coordinateScale, ToModelUv(diffuseUvs?[second] ?? source1.TexCoord, sourceBottomUpUv), textureAlphaOnly, wiiMultiplyVertexAlpha, tint);
            var v2 = MakeXbxVertex(source2, coordinateScale, ToModelUv(diffuseUvs?[third] ?? source2.TexCoord, sourceBottomUpUv), textureAlphaOnly, wiiMultiplyVertexAlpha, tint);
            if (influences == null)
            {
                ModelDocumentGeometryAdapter.AddTriangle(vertices, indices, v0, v1, v2);
            }
            else
            {
                ModelDocumentGeometryAdapter.AddSkinnedTriangle(
                    vertices, indices, influences,
                    v0, MakeXbxSkinInfluence(source0),
                    v1, MakeXbxSkinInfluence(source1),
                    v2, MakeXbxSkinInfluence(source2));
            }
            if (attributeCorners is not null && attributeCorners.Count < vertices.Count)
            {
                attributeCorners.Add(i0);
                attributeCorners.Add(second);
                attributeCorners.Add(third);
            }
        }
    }

    private static ModelBoneInfluences MakeXbxSkinInfluence(XbxVertex vertex)
    {
        if (!vertex.HasSkinData)
        {
            return ModelBoneInfluences.Single(0);
        }

        Span<float> sourceWeights =
        [
            vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.BoneWeight3,
            vertex.BoneWeight4, vertex.BoneWeight5, vertex.BoneWeight6, vertex.BoneWeight7
        ];
        Span<int> sourceJoints =
        [
            vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2, vertex.BoneIndex3,
            vertex.BoneIndex4, vertex.BoneIndex5, vertex.BoneIndex6, vertex.BoneIndex7
        ];
        Span<double> weights = stackalloc double[4];
        Span<int> joints = stackalloc int[4];
        weights.Clear();
        joints.Clear();
        var totalWeight = 0d;
        var compactIndex = 0;
        for (var i = 0; i < sourceWeights.Length; i++)
        {
            if (sourceWeights[i] <= 0f)
            {
                continue;
            }

            // One bone may occupy several source lanes. Both act with the same matrix;
            // Blender vertex groups and the portable skin each need their combined weight.
            var slot = joints[..compactIndex].IndexOf(sourceJoints[i]);
            if (slot < 0)
            {
                if (compactIndex == weights.Length)
                {
                    throw new InvalidDataException("A skinned vertex has more than four distinct bone influences.");
                }
                slot = compactIndex++;
                joints[slot] = sourceJoints[i];
            }
            weights[slot] += sourceWeights[i];
            totalWeight += sourceWeights[i];
        }

        return new ModelBoneInfluences(
            joints[0], joints[1], joints[2], joints[3],
            (float)(weights[0] / totalWeight), (float)(weights[1] / totalWeight),
            (float)(weights[2] / totalWeight), (float)(weights[3] / totalWeight));
    }

    // The prepared diffuse image is top-down. Project 8 stores these authored UVs bottom-up on both consoles.
    internal static Vector2 ToModelUv(Vector2 uv, bool sourceBottomUp) => sourceBottomUp ? new Vector2(uv.X, 1f - uv.Y) : uv;

    private static ModelVertex MakeXbxVertex(XbxVertex vertex, float coordinateScale, Vector2 uv, bool textureAlphaOnly,
        bool? wiiMultiplyVertexAlpha, Vector3? tint)
    {
        // Legacy Xbox/THAW vertex colours use 128 as neutral 1.0 and can reach
        // roughly 2.0 overbright under the D3D MODULATE2X-family convention.
        // P8/PG's later AARRGGBB stream uses ordinary 8-bit UNORM. Pass either range
        // through UNCLAMPED: clamping here crushed every legacy overbright
        // highlight and darkened THAW/THUG2 scenes wherever authored shading sat
        // below 128.
        // The glTF exporter's out-of-range gate routes such meshes to the
        // overbright vertex layout (portable COLOR_0 clamped + raw values in
        // the _PSX_COLOR_0 float attribute), and the .blend path preserves the
        // floats in Blender's FLOAT_COLOR layer, so every consumer stays
        // spec-valid while the true modulation survives.
        var color = vertex.HasColor ? vertex.Color : Vector4.One;
        if (tint is { } factor)
        {
            color *= new Vector4(factor, 1f);
        }

        if (wiiMultiplyVertexAlpha is { } usesWiiAlpha)
        {
            color.W = usesWiiAlpha && vertex.HasColor ? color.W * (128f / 255f) : 1f;
        }
        else if (textureAlphaOnly)
        {
            // Both verified skin shaders exclude vertex alpha from coverage, and so do the Xbox passes that say so.
            color.W = 1f;
        }

        return new ModelVertex(
            vertex.Position * coordinateScale,
            vertex.HasNormal ? ModelDocumentGeometryAdapter.NormalizeOrDefault(vertex.Normal) : Vector3.UnitY,
            color,
            uv);
    }
}
