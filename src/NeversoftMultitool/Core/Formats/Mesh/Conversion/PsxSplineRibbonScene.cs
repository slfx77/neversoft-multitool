// SPDX-License-Identifier: 0BSD

using System.Numerics;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Carries Doctor Octopus's tentacle ribbons into the native scene: camera-facing joints and unlit surfaces.</summary>
/// <remarks>
///     Each ribbon joint turns about its own axis, which follows the joint's animation, toward the camera position: a
///     node-frame lock that turns the sampled orientation (<see cref="SceneBillboardAxisFrame.Node" />), whose front is
///     the joint's front. The faced joint's +X is then normalize(axis x (camera - point)), the side the game's ribbon
///     draw computes, so the skin the scene re-poses with the faced joints draws the game's ribbon. The ribbon faces
///     carry no lit bit and the draw passes no normals (0x0A81 through 0x8007C4D8), so they keep the stored colours
///     however the rest of the figure is lit.
/// </remarks>
internal static class PsxSplineRibbonScene
{
    /// <summary>The camera-facing declaration of one ribbon joint.</summary>
    /// <param name="joint">The joint, with its node-local axis and front.</param>
    /// <returns>The declaration.</returns>
    internal static SceneBillboard Declaration(PsxSplineRibbonJoint joint)
    {
        return new SceneBillboard(SceneBillboardAim.CameraPosition, joint.Axis, false, Vector3.Zero, Vector3.Zero,
            null, joint.Front, null, null, SceneBillboardAxisFrame.Node,
            facingProvenance: SceneValueProvenance.ReverseEngineered,
            facingEvidence: PsxSplineRibbonMetadata.FacingEvidence,
            scheduleProvenance: SceneValueProvenance.ReverseEngineered,
            scheduleEvidence: PsxSplineRibbonMetadata.ScheduleEvidence);
    }

    /// <summary>Gives every ribbon joint's node its camera-facing declaration.</summary>
    /// <param name="nodes">The scene nodes, joints included; the ribbon joints' nodes are replaced.</param>
    /// <param name="jointNodes">The scene node of each bone of the character skeleton.</param>
    /// <param name="ribbons">The ribbons of the character.</param>
    internal static void FaceCamera(SceneNode[] nodes, IReadOnlyList<int> jointNodes,
        IEnumerable<PsxSplineRibbonMetadata> ribbons)
    {
        foreach (var joint in ribbons.SelectMany(static ribbon => ribbon.Joints))
        {
            var index = jointNodes[joint.BoneIndex];
            var node = nodes[index];
            var billboard = Declaration(joint);
            nodes[index] = node.LocalTrs is { } components
                ? new SceneNode(node.Name, components, node.Children, extrasJson: node.ExtrasJson) { Billboard = billboard }
                : new SceneNode(node.Name, node.LocalTransform, node.Children, extrasJson: node.ExtrasJson)
                {
                    Billboard = billboard
                };
        }
    }

    /// <summary>Draws the ribbons' materials at their stored colours, without the scene's lights.</summary>
    /// <param name="materials">The scene materials in document order.</param>
    /// <param name="ribbonMaterials">The document materials the ribbons draw with.</param>
    internal static void DrawUnlit(List<SceneMaterial> materials, IEnumerable<int> ribbonMaterials)
    {
        foreach (var index in ribbonMaterials)
        {
            if ((uint)index >= (uint)materials.Count || materials[index] is not { Unlit: false } lit)
            {
                continue;
            }

            materials[index] = new SceneMaterial(lit.Name, lit.BaseColor, lit.Texture, lit.AlphaMode, lit.AlphaCutoff,
                lit.DoubleSided, true, lit.ExtrasJson)
            {
                MaskEdge = lit.MaskEdge
            };
        }
    }
}
