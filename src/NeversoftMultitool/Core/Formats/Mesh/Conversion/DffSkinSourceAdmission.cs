using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Rejects original DFF skin domains that compatibility preparation repairs or cannot map exactly.</summary>
internal static class DffSkinSourceAdmission
{
    private static readonly Matrix4x4 CoordinateRoot = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);

    /// <summary>Matches complete original palette and per-corner domains to the existing prepared document.</summary>
    /// <param name="document">The prepared single-atomic source document.</param>
    /// <param name="geometry">The original geometry addressed by that atomic.</param>
    /// <param name="skin">The original padded-RwMatrix skin declaration.</param>
    /// <param name="token">Cancels palette, vertex and triangle traversal.</param>
    /// <returns>The reason to preserve compatibility, or null when every source domain is represented.</returns>
    internal static string? Check(ModelDocument document, RwGeometry geometry, RwSkinData skin, CancellationToken token)
    {
        if (skin.NumBones is < 1 or > 256 || skin.Bones.Length != skin.NumBones ||
            skin.NumVertices != geometry.Vertices.Length || skin.NumVertices <= 0 ||
            skin.BoneIndices.LongLength != skin.NumVertices * 4L || skin.BoneWeights.LongLength != skin.NumVertices * 4L)
        {
            return "Incomplete original DFF skin arrays retain compatibility.";
        }
        if (!PaletteMatches(document.Skeletons[0], skin, token))
        {
            return "Unresolved, singular or changed original DFF HAnim/inverse-bind palettes retain compatibility.";
        }
        if (!WeightsSupported(skin, token))
        {
            return "DFF weights outside the native renderer's unchanged four-slot domain retain compatibility.";
        }
        if (!GeometryMatches(document.Meshes[0], geometry, skin, token))
        {
            return "Original DFF triangle/skin correspondence or skin-aware normal voting requires compatibility.";
        }
        return null;
    }

    /// <summary>Verifies HAnim order and the existing bind construction without replacing singular matrices or source identities.</summary>
    private static bool PaletteMatches(ModelSkeleton skeleton, RwSkinData skin, CancellationToken token)
    {
        if (skeleton.BindMode != ModelSkeletonBindMode.Standard || skeleton.RootTransform != CoordinateRoot ||
            skeleton.Bones.Count != skin.NumBones)
        {
            return false;
        }
        var binds = new Matrix4x4[skin.NumBones];
        var parents = new Stack<int>();
        var identities = new HashSet<int>();
        var parent = -1;
        for (var index = 0; index < skin.NumBones; index++)
        {
            token.ThrowIfCancellationRequested();
            var original = skin.Bones[index];
            var bone = skeleton.Bones[index];
            if (original.Index != index || (original.Flags & ~3) != 0 || !identities.Add(original.Id) ||
                !FiniteAffine(original.InverseBindMatrix) || !Matrix4x4.Invert(original.InverseBindMatrix, out binds[index]) ||
                !Finite(binds[index]) || bone.InverseBindMatrix != original.InverseBindMatrix ||
                bone.ParentIndex != parent || bone.NativeChecksum != unchecked((uint)original.Id))
            {
                return false;
            }
            var local = binds[index];
            if (parent >= 0)
            {
                if (!Matrix4x4.Invert(binds[parent], out var inverseParent))
                {
                    return false;
                }
                local *= inverseParent;
            }
            // The source format is padded 3x4 RwMatrix, not a perspective matrix. Match the writer's affine composition.
            local.M14 = local.M24 = local.M34 = 0; local.M44 = 1;
            if (!FiniteAffine(local) || bone.LocalTransform != local)
            {
                return false;
            }
            if ((original.Flags & 2) != 0)
            {
                parents.Push(parent);
            }
            parent = index;
            if ((original.Flags & 1) != 0)
            {
                parent = parents.Count == 0 ? -1 : parents.Pop();
            }
        }
        return parents.Count == 0;
    }

    /// <summary>Preserves source slot order while checking the existing renderer's normalized nonnegative-weight capability.</summary>
    private static bool WeightsSupported(RwSkinData skin, CancellationToken token)
    {
        for (var vertex = 0; vertex < skin.NumVertices; vertex++)
        {
            token.ThrowIfCancellationRequested();
            double total = 0;
            for (var slot = 0; slot < 4; slot++)
            {
                var offset = vertex * 4 + slot;
                var weight = skin.BoneWeights[offset];
                if (skin.BoneIndices[offset] >= skin.NumBones || !float.IsFinite(weight) || weight < 0)
                {
                    return false;
                }
                for (var previous = 0; previous < slot; previous++)
                {
                    if (weight > 0 && skin.BoneWeights[vertex * 4 + previous] > 0 &&
                        skin.BoneIndices[offset] == skin.BoneIndices[vertex * 4 + previous])
                    {
                        return false;
                    }
                }
                total += weight;
            }
            if (Math.Abs(total - 1) > 0.0001)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Matches source triangles in the writer's material-occurrence order without dropping a corner or inventing weights.</summary>
    private static bool GeometryMatches(ModelMesh mesh, RwGeometry geometry, RwSkinData skin, CancellationToken token)
    {
        var groups = geometry.Triangles.GroupBy(static triangle => triangle.MaterialIndex).ToArray();
        if (groups.Length != mesh.Primitives.Count)
        {
            return false;
        }
        for (var group = 0; group < groups.Length; group++)
        {
            token.ThrowIfCancellationRequested();
            var primitive = mesh.Primitives[group];
            var triangles = groups[group].ToArray();
            if ((uint)groups[group].Key >= (uint)geometry.Materials.Length || primitive.MaterialIndex != groups[group].Key ||
                primitive.Skin is not { SkeletonIndex: 0 } binding ||
                primitive.Vertices.LongLength != triangles.LongLength * 3 ||
                primitive.Indices.Length != primitive.Vertices.Length || binding.Influences.Length != primitive.Vertices.Length)
            {
                return false;
            }
            var votes = new Dictionary<ModelVertex, ModelBoneInfluences>();
            var corner = 0;
            foreach (var triangle in triangles)
            {
                token.ThrowIfCancellationRequested();
                if (!CornerMatches(primitive, geometry, skin, triangle.V0, corner++, votes) ||
                    !CornerMatches(primitive, geometry, skin, triangle.V1, corner++, votes) ||
                    !CornerMatches(primitive, geometry, skin, triangle.V2, corner++, votes))
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Checks one exact corner and refuses duplicate geometry with different influences that changes the existing normal-vote policy.</summary>
    private static bool CornerMatches(ModelPrimitive primitive, RwGeometry geometry, RwSkinData skin,
        int originalIndex, int corner, Dictionary<ModelVertex, ModelBoneInfluences> votes)
    {
        if ((uint)originalIndex >= (uint)geometry.Vertices.Length || primitive.Indices[corner] != corner)
        {
            return false;
        }
        var vertex = primitive.Vertices[corner];
        var normal = geometry.Normals is { } normals && originalIndex < normals.Length
            ? ModelDocumentGeometryAdapter.NormalizeOrDefault(normals[originalIndex]) : Vector3.UnitY;
        var color = geometry.Colors is { } colors && originalIndex < colors.Length
            ? RwGeometryWriter.ToColor(colors[originalIndex]) : Vector4.One;
        var uv = geometry.UVs is { } uvs && originalIndex < uvs.Length ? uvs[originalIndex] : Vector2.Zero;
        if (vertex.Position != geometry.Vertices[originalIndex] || vertex.Normal != normal || vertex.Color != color || vertex.TexCoord != uv)
        {
            return false;
        }
        var offset = originalIndex * 4;
        var expected = new ModelBoneInfluences(skin.BoneIndices[offset], skin.BoneIndices[offset + 1],
            skin.BoneIndices[offset + 2], skin.BoneIndices[offset + 3], skin.BoneWeights[offset],
            skin.BoneWeights[offset + 1], skin.BoneWeights[offset + 2], skin.BoneWeights[offset + 3]);
        if (primitive.Skin!.Influences[corner] != expected ||
            (votes.TryGetValue(vertex, out var previous) && previous != expected))
        {
            return false;
        }
        votes[vertex] = expected;
        return true;
    }

    /// <summary>Checks the twelve semantic padded-RwMatrix values and the prepared affine border.</summary>
#pragma warning disable S1244 // The affine border is exact source structure; a tolerance would admit perspective.
    private static bool FiniteAffine(Matrix4x4 value) => Finite(value) &&
        value.M14.Equals(0f) && value.M24.Equals(0f) && value.M34.Equals(0f) && value.M44.Equals(1f);
#pragma warning restore S1244

    /// <summary>Rejects nonfinite inverse, bind and local values before they can reach native pose evaluation.</summary>
    private static bool Finite(Matrix4x4 value) =>
        float.IsFinite(value.M11) && float.IsFinite(value.M12) && float.IsFinite(value.M13) && float.IsFinite(value.M14) &&
        float.IsFinite(value.M21) && float.IsFinite(value.M22) && float.IsFinite(value.M23) && float.IsFinite(value.M24) &&
        float.IsFinite(value.M31) && float.IsFinite(value.M32) && float.IsFinite(value.M33) && float.IsFinite(value.M34) &&
        float.IsFinite(value.M41) && float.IsFinite(value.M42) && float.IsFinite(value.M43) && float.IsFinite(value.M44);
}
