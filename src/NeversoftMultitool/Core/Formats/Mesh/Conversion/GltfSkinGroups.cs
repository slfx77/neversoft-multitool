using System.Numerics;
using SharpGLTF.Scenes;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>A glTF node can bind one skin. Keep consecutive primitives together when their joints and binds agree.</summary>
internal sealed record GltfSkinGroups(ModelMesh Mesh, (NodeBuilder Node, Matrix4x4 InverseBindMatrix)[] Joints)
{
    internal static IEnumerable<GltfSkinGroups> Create(ModelMesh mesh,
        IReadOnlyList<(NodeBuilder Node, Matrix4x4 InverseBindMatrix)[]> skeletons)
    {
        var start = 0;
        while (start < mesh.Primitives.Count)
        {
            if (mesh.Primitives[start].Skin is not { } binding || (uint)binding.SkeletonIndex >= skeletons.Count)
            {
                start++;
                continue;
            }

            var end = start + 1;
            while (end < mesh.Primitives.Count && SameBinding(binding, mesh.Primitives[end].Skin))
            {
                end++;
            }
            var group = mesh;
            if (start != 0 || end != mesh.Primitives.Count)
            {
                group = new ModelMesh { Name = mesh.Name };
                group.NativeMetadata.AddRange(mesh.NativeMetadata);
                group.Primitives.AddRange(mesh.Primitives.GetRange(start, end - start));
            }

            var joints = skeletons[binding.SkeletonIndex];
            if (binding.InverseBindMatrices is { } matrices)
            {
                if (matrices.Length != joints.Length)
                {
                    throw new InvalidDataException($"Mesh '{mesh.Name}' has {matrices.Length} inverse binds for {joints.Length} joints.");
                }
                joints = joints.ToArray();
                for (var i = 0; i < joints.Length; i++)
                {
                    joints[i].InverseBindMatrix = matrices[i];
                }
            }
            yield return new GltfSkinGroups(group, joints);
            start = end;
        }
    }

    private static bool SameBinding(ModelSkinBinding first, ModelSkinBinding? other) =>
        other is not null && first.SkeletonIndex == other.SkeletonIndex &&
        (ReferenceEquals(first.InverseBindMatrices, other.InverseBindMatrices) ||
         first.InverseBindMatrices is { } a && other.InverseBindMatrices is { } b && a.AsSpan().SequenceEqual(b));
}
