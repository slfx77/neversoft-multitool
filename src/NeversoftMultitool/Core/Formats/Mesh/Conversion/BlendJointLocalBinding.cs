using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Preflight for the explicit, scoped Blender joint-local deformation contract.</summary>
internal static class BlendJointLocalBinding
{
    internal const string ManifestMode = "FlatJointLocalIdentityInverseBindV1";
    private const double QuaternionLengthSquaredTolerance = 1e-6;

    internal static void Validate(ModelDocument document)
    {
        var markedSkeletons = new HashSet<int>();
        for (var i = 0; i < document.Skeletons.Count; i++)
        {
            var skeleton = document.Skeletons[i];
            if (skeleton.BindMode == ModelSkeletonBindMode.Standard)
            {
                continue;
            }

            if (skeleton.BindMode != ModelSkeletonBindMode.FlatJointLocalIdentityInverseBind)
            {
                throw Invalid($"skeleton '{skeleton.Name}' has an unknown bind mode");
            }

            markedSkeletons.Add(i);
            if (skeleton.RootTransform != Matrix4x4.Identity || skeleton.Bones.Count == 0)
            {
                throw Invalid($"skeleton '{skeleton.Name}' requires an identity root and nonempty flat joints");
            }

            foreach (var bone in skeleton.Bones)
            {
                if (bone.ParentIndex != -1 || bone.InverseBindMatrix != Matrix4x4.Identity)
                {
                    throw Invalid($"bone '{bone.Name}' requires no parent and an exact identity inverse bind");
                }

                if (!ModelTransformDecomposition.TryDecomposeFiniteAffine(bone.LocalTransform, out _, out _, out _))
                {
                    throw Invalid($"bone '{bone.Name}' requires finite affine TRS without loss");
                }
            }
        }

        if (markedSkeletons.Count == 0)
        {
            return;
        }

        var markedMeshes = new HashSet<int>();
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            foreach (var primitive in document.Meshes[meshIndex].Primitives)
            {
                if (primitive.Skin is not { } skin)
                {
                    continue;
                }

                if ((uint)skin.SkeletonIndex >= (uint)document.Skeletons.Count)
                {
                    throw Invalid($"primitive '{primitive.Name}' targets an invalid skeleton");
                }

                if (!markedSkeletons.Contains(skin.SkeletonIndex))
                {
                    continue;
                }

                markedMeshes.Add(meshIndex);
                ValidatePrimitive(primitive, document.Skeletons[skin.SkeletonIndex].Bones.Count);
            }
        }

        ValidatePlacement(document, markedMeshes);
        ValidateAnimations(document, markedSkeletons, markedMeshes);
    }

    private static void ValidatePrimitive(ModelPrimitive primitive, int boneCount)
    {
        var influences = primitive.Skin!.Influences;
        if (influences.Length != primitive.Vertices.Length)
        {
            throw Invalid($"primitive '{primitive.Name}' requires one influence record per vertex");
        }

        if (primitive.Topology != ModelPrimitiveTopology.Triangles || primitive.MorphTargets is { Count: > 0 })
        {
            throw Invalid($"primitive '{primitive.Name}' requires triangle topology without morph targets");
        }

        foreach (var index in primitive.Indices)
        {
            if ((uint)index >= (uint)primitive.Vertices.Length)
            {
                throw Invalid($"primitive '{primitive.Name}' has an invalid triangle index");
            }
        }

        for (var vertexIndex = 0; vertexIndex < primitive.Vertices.Length; vertexIndex++)
        {
            var position = primitive.Vertices[vertexIndex].Position;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            {
                throw Invalid($"primitive '{primitive.Name}' has a nonfinite local position");
            }

            var influence = influences[vertexIndex];
            ReadOnlySpan<int> joints = [influence.Joint0, influence.Joint1, influence.Joint2, influence.Joint3];
            ReadOnlySpan<float> weights = [influence.Weight0, influence.Weight1, influence.Weight2, influence.Weight3];
            var active = 0;
            for (var lane = 0; lane < weights.Length; lane++)
            {
                if (weights[lane].Equals(0f))
                {
                    continue;
                }

                if (!weights[lane].Equals(1f) || (uint)joints[lane] >= (uint)boneCount)
                {
                    throw Invalid($"primitive '{primitive.Name}' requires one valid rigid joint influence per vertex");
                }

                active++;
            }

            if (active != 1)
            {
                throw Invalid($"primitive '{primitive.Name}' requires exactly one weight of one per vertex");
            }
        }
    }

    private static void ValidatePlacement(ModelDocument document, IReadOnlySet<int> markedMeshes)
    {
        var parents = new List<int>?[document.Nodes.Count];
        var pending = new Queue<int>();
        for (var nodeIndex = 0; nodeIndex < document.Nodes.Count; nodeIndex++)
        {
            var node = document.Nodes[nodeIndex];
            if (node.MeshIndex is { } meshIndex && markedMeshes.Contains(meshIndex))
            {
                pending.Enqueue(nodeIndex);
            }

            foreach (var child in node.ChildNodeIndices)
            {
                if ((uint)child >= (uint)document.Nodes.Count)
                {
                    throw Invalid($"node '{node.Name}' references an invalid child");
                }

                (parents[child] ??= []).Add(nodeIndex);
            }
        }

        var visited = new bool[document.Nodes.Count];
        while (pending.TryDequeue(out var nodeIndex))
        {
            if (visited[nodeIndex])
            {
                continue;
            }

            visited[nodeIndex] = true;
            var node = document.Nodes[nodeIndex];
            if (node.Transform != Matrix4x4.Identity)
            {
                throw Invalid($"node '{node.Name}' and all ancestors of a joint-local mesh require identity placement");
            }

            if (parents[nodeIndex] is { } ancestors)
            {
                foreach (var ancestor in ancestors)
                {
                    pending.Enqueue(ancestor);
                }
            }
        }

        // Reject cycles only in the marked mesh ancestry, without recursion or
        // changing the interpretation of unrelated ordinary node subgraphs.
        var incomingEdges = new int[document.Nodes.Count];
        var ancestorCount = 0;
        for (var nodeIndex = 0; nodeIndex < document.Nodes.Count; nodeIndex++)
        {
            if (!visited[nodeIndex])
            {
                continue;
            }

            ancestorCount++;
            incomingEdges[nodeIndex] = parents[nodeIndex]?.Count ?? 0;
            if (incomingEdges[nodeIndex] == 0)
            {
                pending.Enqueue(nodeIndex);
            }
        }

        var resolvedCount = 0;
        while (pending.TryDequeue(out var nodeIndex))
        {
            resolvedCount++;
            foreach (var child in document.Nodes[nodeIndex].ChildNodeIndices)
            {
                if (visited[child] && --incomingEdges[child] == 0)
                {
                    pending.Enqueue(child);
                }
            }
        }

        if (resolvedCount != ancestorCount)
        {
            throw Invalid("joint-local mesh ancestry contains a cycle");
        }
    }

    private static void ValidateAnimations(
        ModelDocument document, IReadOnlySet<int> markedSkeletons, IReadOnlySet<int> markedMeshes)
    {
        foreach (var animation in document.Animations)
        {
            if (animation.MorphChannel is { } morph && markedMeshes.Contains(morph.MeshIndex))
            {
                throw Invalid($"animation '{animation.Name}' cannot morph a joint-local mesh");
            }

            // The package importer currently creates one Blender Action per clip,
            // not per rig. Shared bone names would alias FCurve paths across rigs.
            // Scope the new representation to one rig per clip; ordinary-only
            // clips retain their existing behavior, and separate rigs/clips coexist.
            if (animation.Channels.Any(channel => markedSkeletons.Contains(channel.SkeletonIndex)) &&
                animation.Channels.Select(static channel => channel.SkeletonIndex).Distinct().Skip(1).Any())
            {
                throw Invalid($"animation '{animation.Name}' requires one skeleton per joint-local clip");
            }

            var channels = new HashSet<(int Skeleton, int Bone, ModelAnimationProperty Property)>();
            foreach (var channel in animation.Channels)
            {
                if ((uint)channel.SkeletonIndex >= (uint)document.Skeletons.Count)
                {
                    throw Invalid($"animation '{animation.Name}' targets an invalid skeleton");
                }

                if (!markedSkeletons.Contains(channel.SkeletonIndex))
                {
                    continue;
                }

                if ((uint)channel.BoneIndex >= (uint)document.Skeletons[channel.SkeletonIndex].Bones.Count)
                {
                    throw Invalid($"animation '{animation.Name}' targets an invalid joint");
                }

                if (channel.Property is not (ModelAnimationProperty.Translation or
                    ModelAnimationProperty.Rotation or ModelAnimationProperty.Scale))
                {
                    throw Invalid($"animation '{animation.Name}' has an unknown joint property");
                }

                if (channel.Interpolation is not (ModelAnimationInterpolation.Linear or ModelAnimationInterpolation.Step
                    ))
                {
                    throw Invalid($"animation '{animation.Name}' requires linear or step interpolation");
                }

                if (!channels.Add((channel.SkeletonIndex, channel.BoneIndex, channel.Property)))
                {
                    throw Invalid($"animation '{animation.Name}' duplicates a joint property channel");
                }

                if (channel.Times.Length == 0 ||
                    channel.Values.Length != (long)channel.Times.Length * channel.ValueStride)
                {
                    throw Invalid($"animation '{animation.Name}' has incomplete joint key data");
                }

                var previousTime = -1f;
                foreach (var time in channel.Times)
                {
                    if (!float.IsFinite(time) || time < 0f || time <= previousTime)
                    {
                        throw Invalid(
                            $"animation '{animation.Name}' requires finite, nonnegative, strictly increasing times");
                    }

                    previousTime = time;
                }

                foreach (var value in channel.Values)
                {
                    if (!float.IsFinite(value))
                    {
                        throw Invalid($"animation '{animation.Name}' has a nonfinite joint value");
                    }
                }

                if (channel.Property != ModelAnimationProperty.Rotation)
                {
                    continue;
                }

                for (var key = 0; key < channel.Times.Length; key++)
                {
                    var offset = key * 4;
                    var x = (double)channel.Values[offset];
                    var y = (double)channel.Values[offset + 1];
                    var z = (double)channel.Values[offset + 2];
                    var w = (double)channel.Values[offset + 3];
                    if (Math.Abs(x * x + y * y + z * z + w * w - 1d) > QuaternionLengthSquaredTolerance)
                    {
                        throw Invalid($"animation '{animation.Name}' requires unit joint quaternions");
                    }
                }
            }
        }
    }

    private static InvalidDataException Invalid(string reason)
    {
        return new InvalidDataException($"Blender {ManifestMode}: {reason}.");
    }
}
