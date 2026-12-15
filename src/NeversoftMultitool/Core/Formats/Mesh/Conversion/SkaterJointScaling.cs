// SPDX-License-Identifier: 0BSD
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Scales single joints of a skater's rig the way the Underground engine does.</summary>
internal static class SkaterJointScaling
{
    /// <summary>A joint's scale.</summary>
    /// <param name="Factor">The factors along the joint's own axes.</param>
    /// <param name="Inherited">Whether the joints below it scale and move with it.</param>
    internal readonly record struct Scale(Vector3 Factor, bool Inherited);

    /// <summary>Prepares a fresh rig once, before any skin binds. Its joint and animation indices stay the same.</summary>
    /// <param name="skeleton">The rig. An inherited scale adds a parent joint at its end.</param>
    /// <param name="scales">The scales, by joint index.</param>
    /// <returns>The inverse bind matrices the skins have to use.</returns>
    internal static Matrix4x4[] Apply(ModelSkeleton skeleton, IReadOnlyDictionary<int, Scale> scales)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(scales);
        var inverse = skeleton.Bones.Select(bone => bone.InverseBindMatrix).ToList();
        foreach (var (index, scale) in scales.OrderBy(entry => entry.Key))
        {
            if (scale.Factor == Vector3.One)
            {
                continue;
            }

            var transform = Matrix4x4.CreateScale(scale.Factor);
            if (!scale.Inherited)
            {
                // Local basis-row scale is applied after building the animated hierarchy, before inverse-neutral multiplication.
                inverse[index] *= transform;
                continue;
            }

            // Native row vectors use localAnimated * scale * parentWorld here. A static parent
            // preserves this order, including animated translations and shear from nonuniform scales.
            var bone = skeleton.Bones[index];
            var parent = skeleton.Bones.Count;
            skeleton.Bones.Add(new ModelBone
            {
                Name = $"{bone.Name}__body_scale",
                ParentIndex = bone.ParentIndex,
                LocalTransform = transform
            });
            inverse.Add(Matrix4x4.Identity);
            skeleton.Bones[index] = new ModelBone
            {
                Name = bone.Name,
                NativeChecksum = bone.NativeChecksum,
                ParentIndex = parent,
                LocalTransform = bone.LocalTransform,
                InverseBindMatrix = bone.InverseBindMatrix
            };
        }

        return [.. inverse];
    }
}
