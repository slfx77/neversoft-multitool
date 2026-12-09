// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Writes Doctor Octopus's ribbon joints into the Blender package so that Blender can turn them to its camera.</summary>
/// <remarks>
///     <para>
///         The document rests each ribbon joint with the document's axes and keeps the joint's own frame in its axis and
///         front (<see cref="PsxSplineRibbonJoint" />). Blender's Locked Track constraint locks and aims only a bone's own
///         axes, so the package writes such a joint in its own frame instead: its rest becomes its frame placed at its
///         origin, its inverse bind follows, and every rotation key is turned by the same frame. The bone's +Y is then the
///         axis and its +Z the front, the skinned vertices deform exactly as before, and the declaration names +Y and +Z.
///     </para>
///     <para>
///         The joints are roots with no children, so re-expressing one changes no other bone. The package is written from
///         the model document alone; the GLB writer keeps the document's own rests.
///     </para>
/// </remarks>
internal static class BlendNodeLockedBillboards
{
    /// <summary>The declaration of every re-expressed joint: turn about +Y, aim +Z at the camera position.</summary>
    internal static BlendNodeLockedBillboardManifest Declaration => new()
    {
        Axis = [0f, 1f, 0f],
        Front = [0f, 0f, 1f],
        Aim = "CameraPosition"
    };

    /// <summary>Finds the ribbon joints the document's primitives name, with each joint's own frame.</summary>
    /// <param name="document">The packaged document.</param>
    /// <returns>The rotation from each joint's own axes to its rest axes, by skeleton and bone.</returns>
    internal static Dictionary<(int Skeleton, int Bone), Quaternion> Collect(ModelDocument document)
    {
        var frames = new Dictionary<(int Skeleton, int Bone), Quaternion>();
        foreach (var primitive in document.Meshes.SelectMany(static mesh => mesh.Primitives))
        {
            if (primitive.Skin is not { } skin)
            {
                continue;
            }

            foreach (var joint in primitive.NativeMetadata.OfType<PsxSplineRibbonMetadata>()
                         .SelectMany(static ribbon => ribbon.Joints))
            {
                var axis = Vector3.Normalize(joint.Axis);
                var front = Vector3.Normalize(joint.Front - axis * Vector3.Dot(joint.Front, axis));
                var side = Vector3.Cross(axis, front);
                frames[(skin.SkeletonIndex, joint.BoneIndex)] = Quaternion.Normalize(
                    Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                        side.X, side.Y, side.Z, 0f,
                        axis.X, axis.Y, axis.Z, 0f,
                        front.X, front.Y, front.Z, 0f,
                        0f, 0f, 0f, 1f)));
            }
        }

        return frames;
    }

    /// <summary>A joint's rest and inverse bind written in its own frame.</summary>
    /// <param name="bone">The document bone.</param>
    /// <param name="frame">The rotation from the joint's own axes to its rest axes.</param>
    /// <returns>The rest, turned by the frame first, and the inverse bind that keeps the skin's rest.</returns>
    internal static (Matrix4x4 LocalTransform, Matrix4x4 InverseBindMatrix) RestInFrame(ModelBone bone,
        Quaternion frame)
    {
        return (Matrix4x4.CreateFromQuaternion(frame) * bone.LocalTransform,
            bone.InverseBindMatrix * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(frame)));
    }

    /// <summary>A joint's rotation keys written in its own frame: each key turned by the frame first.</summary>
    /// <param name="values">The keys, X, Y, Z and W each.</param>
    /// <param name="frame">The rotation from the joint's own axes to its rest axes.</param>
    /// <returns>The turned keys.</returns>
    internal static float[] RotationsInFrame(float[] values, Quaternion frame)
    {
        var turned = new float[values.Length];
        for (var offset = 0; offset + 3 < values.Length; offset += 4)
        {
            var key = Quaternion.Normalize(new Quaternion(values[offset], values[offset + 1], values[offset + 2],
                values[offset + 3]) * frame);
            turned[offset] = key.X;
            turned[offset + 1] = key.Y;
            turned[offset + 2] = key.Z;
            turned[offset + 3] = key.W;
        }

        return turned;
    }
}
