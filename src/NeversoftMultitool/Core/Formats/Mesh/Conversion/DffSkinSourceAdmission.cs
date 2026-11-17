using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Rejects original DFF skin domains that compatibility preparation repairs or cannot map exactly.</summary>
internal static class DffSkinSourceAdmission
{
    private static readonly Matrix4x4 CoordinateRoot = new(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);

    /// <summary>Matches original frame ancestry, palette and per-corner domains to the existing prepared document.</summary>
    /// <param name="document">The prepared document with one merged mesh and one unchanged palette.</param>
    /// <param name="clump">Original atomic occurrences, geometry and padded-RwMatrix skin declarations.</param>
    /// <param name="token">Cancels frame ancestry, palette, vertex and triangle traversal.</param>
    /// <param name="sourceCoordinateRoot">Allows the original root only when it is exactly the already represented palette coordinate root.</param>
    /// <returns>The reason to preserve compatibility, or null when every source domain is represented.</returns>
    internal static string? Check(ModelDocument document, RwDffClump clump, CancellationToken token,
        bool sourceCoordinateRoot = false)
    {
        if (!AtomicFramesAreIdentity(clump, token) &&
            !(sourceCoordinateRoot && AtomicFramesMatchPaletteRoot(clump, document.Skeletons[0], token)))
        {
            return "Original DFF atomic frame transforms or unresolved ancestry retain compatibility.";
        }
        var materialOffsets = new int[clump.Geometries.Length];
        var materialCount = 0;
        for (var index = 0; index < clump.Geometries.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            materialOffsets[index] = materialCount;
            materialCount = checked(materialCount + clump.Geometries[index].Materials.Length);
        }
        if (document.Materials.Count != materialCount)
        {
            return "Changed original DFF material occurrences retain compatibility.";
        }
        var primitiveIndex = 0;
        var votes = new Dictionary<int, Dictionary<ModelVertex, ModelBoneInfluences>>();
        // The retained PS2 palette uses 0x08 together with the ordinary two hierarchy bits.
        // This observation has no inferred flag name and does not widen general DFF admission.
        // The specialized caller must still complete its separate material/program qualification.
        var allowedBoneFlags = sourceCoordinateRoot && clump is { SourceLibraryId: 0x310, FreshPs2Metadata: not null }
            ? 0x0B : 0x03;
        foreach (var atomic in clump.Atomics)
        {
            token.ThrowIfCancellationRequested();
            if ((uint)atomic.GeometryIndex >= (uint)clump.Geometries.Length || atomic.SkinData is not { } skin)
            {
                return "Unresolved or unskinned DFF atomic occurrences retain compatibility.";
            }
            var geometry = clump.Geometries[atomic.GeometryIndex];
            if (skin.NumBones is < 1 or > 256 || skin.Bones.Length != skin.NumBones ||
                skin.NumVertices != geometry.Vertices.Length || skin.NumVertices <= 0 ||
                skin.BoneIndices.LongLength != skin.NumVertices * 4L || skin.BoneWeights.LongLength != skin.NumVertices * 4L)
            {
                return "Incomplete original DFF skin arrays retain compatibility.";
            }
            if (!PaletteMatches(document.Skeletons[0], skin, allowedBoneFlags, token))
            {
                return "Unresolved, singular or differing original DFF HAnim/inverse-bind palettes retain compatibility.";
            }
            if (!WeightsSupported(skin, token))
            {
                return "DFF weights outside the native renderer's unchanged four-slot domain retain compatibility.";
            }
            if (!GeometryMatches(document.Meshes[0], geometry, skin, materialOffsets[atomic.GeometryIndex],
                ref primitiveIndex, votes, token))
            {
                return "Original DFF triangle/skin correspondence or skin-aware normal voting requires compatibility.";
            }
        }
        if (primitiveIndex != document.Meshes[0].Primitives.Count)
        {
            return "Changed original DFF primitive occurrences retain compatibility.";
        }
        return null;
    }

    /// <summary>Represents a fresh source's exact top-level coordinate frame once through the existing skin root.</summary>
    /// <remarks>Only this exact source matrix is supported: arbitrary transforms, parent chains and mixed atomic
    /// frames are not folded into the palette. Work is O(A), space O(1), with cancellation before each borrowed atomic.</remarks>
    private static bool AtomicFramesMatchPaletteRoot(RwDffClump clump, ModelSkeleton skeleton, CancellationToken token)
    {
        if (skeleton.RootTransform != CoordinateRoot || clump.Atomics.Length == 0)
        {
            return false;
        }
        var firstFrame = clump.Atomics[0]?.FrameIndex ?? -1;
        foreach (var atomic in clump.Atomics)
        {
            token.ThrowIfCancellationRequested();
            if (atomic is null || atomic.FrameIndex != firstFrame || (uint)firstFrame >= (uint)clump.Frames.Length ||
                clump.Frames[firstFrame] is not { ParentIndex: -1 } frame || frame.LocalTransform != skeleton.RootTransform)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Refuses frame transforms omitted by the writer's single identity mesh and separate palette root.</summary>
    /// <param name="clump">Borrowed original atomics and frames; only referenced ancestry is examined.</param>
    /// <param name="token">Cancels before allocating state, at each atomic and at each ancestry step.</param>
    /// <returns>Whether every referenced frame has an exact identity local transform and reaches parent -1 without a cycle.</returns>
    /// <remarks>Nonidentity locals are not composed, normalized or accepted through approximate cancellation.
    /// Each newly reached frame is expanded once and marked complete once; cached ancestry costs constant work per atomic.
    /// Total cost is O(F + A) time and O(F) scratch bytes for F source frames and A atomics,
    /// without recursion, source mutation or external I/O.</remarks>
    private static bool AtomicFramesAreIdentity(RwDffClump clump, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var states = new byte[clump.Frames.Length]; // 0: unseen; 1: current chain; 2: identity ancestry proved.
        foreach (var atomic in clump.Atomics)
        {
            token.ThrowIfCancellationRequested();
            if (atomic is null || (uint)atomic.FrameIndex >= (uint)clump.Frames.Length)
            {
                return false;
            }
            var frameIndex = atomic.FrameIndex;
            while (frameIndex != -1)
            {
                token.ThrowIfCancellationRequested();
                if ((uint)frameIndex >= (uint)clump.Frames.Length || states[frameIndex] == 1)
                {
                    return false;
                }
                if (states[frameIndex] == 2)
                {
                    break;
                }
                var frame = clump.Frames[frameIndex];
                if (frame is null || frame.LocalTransform != Matrix4x4.Identity)
                {
                    return false;
                }
                states[frameIndex] = 1;
                frameIndex = frame.ParentIndex;
            }
            frameIndex = atomic.FrameIndex;
            while (frameIndex != -1 && states[frameIndex] == 1)
            {
                token.ThrowIfCancellationRequested();
                states[frameIndex] = 2;
                frameIndex = clump.Frames[frameIndex].ParentIndex;
            }
        }
        return true;
    }

    /// <summary>Verifies HAnim order and the existing bind construction without replacing singular matrices or source identities.</summary>
    private static bool PaletteMatches(ModelSkeleton skeleton, RwSkinData skin, int allowedBoneFlags, CancellationToken token)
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
            if (original.Index != index || (original.Flags & ~allowedBoneFlags) != 0 || !identities.Add(original.Id) ||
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
    private static bool GeometryMatches(ModelMesh mesh, RwGeometry geometry, RwSkinData skin, int materialOffset,
        ref int primitiveIndex, Dictionary<int, Dictionary<ModelVertex, ModelBoneInfluences>> materialVotes,
        CancellationToken token)
    {
        var groups = geometry.Triangles.GroupBy(static triangle => triangle.MaterialIndex).ToArray();
        if (groups.Length == 0 || groups.Length > mesh.Primitives.Count - primitiveIndex)
        {
            return false;
        }
        for (var group = 0; group < groups.Length; group++)
        {
            token.ThrowIfCancellationRequested();
            var primitive = mesh.Primitives[primitiveIndex++];
            var triangles = groups[group].ToArray();
            var material = materialOffset + groups[group].Key;
            if ((uint)groups[group].Key >= (uint)geometry.Materials.Length || primitive.MaterialIndex != material ||
                primitive.Skin is not { SkeletonIndex: 0 } binding ||
                primitive.Vertices.LongLength != triangles.LongLength * 3 ||
                primitive.Indices.Length != primitive.Vertices.Length || binding.Influences.Length != primitive.Vertices.Length)
            {
                return false;
            }
            if (!materialVotes.TryGetValue(material, out var votes))
            {
                votes = [];
                materialVotes.Add(material, votes);
            }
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
