// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Scenes;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Declares in the GLB which joints turn about their own axis toward the camera: Doctor Octopus's ribbon points.</summary>
/// <remarks>
///     The joints are ordinary skinned joints whose channels carry the facing baked at each key, so a viewer that reads
///     no extras still draws the ribbons. Each ribbon joint node also carries <c>neversoftNodeLockedBillboard</c>: the
///     node-local axis it turns about, the node-local front the turn aims, and <c>cameraPosition</c>, the aim from the
///     joint's origin to the camera's position (<see cref="PsxSplineRibbonMetadata" />). The joints rest with the
///     document's axes, so the two directions are those of the joint's rest frame in glTF space.
/// </remarks>
internal static class GltfSplineRibbonJointExtras
{
    /// <summary>The extras key on a ribbon joint node.</summary>
    internal const string Key = "neversoftNodeLockedBillboard";

    /// <summary>Adds the declaration to every ribbon joint the document's primitives name.</summary>
    /// <param name="joints">The joint node of every bone of every skeleton.</param>
    /// <param name="document">The exported document.</param>
    internal static void Apply((NodeBuilder Node, Matrix4x4 InverseBindMatrix)[][] joints, ModelDocument document)
    {
        foreach (var primitive in document.Meshes.SelectMany(static mesh => mesh.Primitives))
        {
            if (primitive.Skin is not { } skin || (uint)skin.SkeletonIndex >= (uint)joints.Length)
            {
                continue;
            }

            foreach (var ribbon in primitive.NativeMetadata.OfType<PsxSplineRibbonMetadata>())
            {
                foreach (var joint in ribbon.Joints)
                {
                    if ((uint)joint.BoneIndex >= (uint)joints[skin.SkeletonIndex].Length)
                    {
                        continue;
                    }

                    var node = joints[skin.SkeletonIndex][joint.BoneIndex].Node;
                    var extras = node.Extras as JsonObject ?? new JsonObject();
                    extras[Key] = new JsonObject
                    {
                        ["axis"] = new JsonArray(joint.Axis.X, joint.Axis.Y, joint.Axis.Z),
                        ["front"] = new JsonArray(joint.Front.X, joint.Front.Y, joint.Front.Z),
                        ["aim"] = "cameraPosition"
                    };
                    node.Extras = extras;
                }
            }
        }
    }
}
