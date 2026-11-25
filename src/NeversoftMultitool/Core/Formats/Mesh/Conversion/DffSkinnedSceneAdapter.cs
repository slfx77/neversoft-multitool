using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Maps source-complete DFF skins and admitted THPS3 clips to the existing native scene contracts.</summary>
/// <remarks>Unsupported clips, morphs, differing atomic palettes and repaired skin domains retain compatibility. All four
/// original influence slots and inverse binds are copied without normalization or palette remapping.</remarks>
internal static class DffSkinnedSceneAdapter
{
    /// <summary>Preserves static DFF admission and separately qualifies the original skinned rest domain.</summary>
    /// <param name="document">The completed parser/writer document with its original source declarations.</param>
    /// <param name="sourceIdentity">The exact caller-owned occurrence label, never a source lease.</param>
    /// <param name="scene">An independent complete scene on success.</param>
    /// <param name="unsupportedReason">The capability requiring compatibility, or null.</param>
    /// <param name="cancellationToken">Cancels admission and copying before publication.</param>
    /// <returns>Whether the complete native rest presentation is supported.</returns>
    internal static bool TryAdaptForNativePreview(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedModelDocument? scene, out string? unsupportedReason,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        if (document.Skeletons.Count > 0 && document.NativeSource is RenderWareDffNativeSource { Clump.NativePreviewUnsupportedReason: { } sourceReason })
        {
            scene = null;
            unsupportedReason = sourceReason;
            return false;
        }
        if (document.Skeletons.Count > 0 && document.NativeSource is RenderWareDffNativeSource source &&
            source.Clump.Geometries.Any(static geometry => geometry is not null &&
                geometry.Materials.Any(static material => material.NeversoftMaterial is not null)))
        {
            return DffPs2SkinSceneAdapter.TryAdapt(document, sourceIdentity, out scene, out unsupportedReason, cancellationToken);
        }
        return document.Skeletons.Count == 0
            ? DdmNeutralSceneAdapter.TryAdaptStaticDffForNativePreview(document, sourceIdentity,
                out scene, out unsupportedReason, cancellationToken)
            : DdmNeutralSceneAdapter.TryAdaptSkinnedDffForNativePreview(document, sourceIdentity,
                out scene, out unsupportedReason, cancellationToken);
    }

    /// <summary>Checks original domains before the common DFF surface/geometry copy may accept skin data.</summary>
    /// <param name="document">The stable parser/writer document.</param>
    /// <param name="token">Cancels every original palette/vertex group.</param>
    /// <param name="sourceCoordinateRoot">The specialized program can represent an exact original coordinate root through its existing palette root.</param>
    /// <returns>An explicit compatibility reason, or null for the complete supported domain.</returns>
    internal static string? UnsupportedReason(ModelDocument document, CancellationToken token, bool sourceCoordinateRoot = false)
    {
        token.ThrowIfCancellationRequested();
        if (document.SourceKind != ModelSourceKind.RenderWareDff ||
            document.NativeSource is not RenderWareDffNativeSource source ||
            source.Clump.Atomics.Length == 0 || source.Clump.Geometries.Length == 0)
        {
            return "DFF rest skin preview requires complete original skinned atomics and geometry.";
        }
        if (document.Skeletons.Count != 1 || document.Meshes.Count != 1 || document.Nodes.Count != 1 ||
            document.Nodes[0].MeshIndex != 0 || document.Nodes[0].Transform != Matrix4x4.Identity ||
            document.Nodes[0].ChildNodeIndices.Count != 0)
        {
            return "DFF rest skin preview requires the original single mesh and palette binding.";
        }
        return DffSkinSourceAdmission.Check(document, source.Clump, token, sourceCoordinateRoot)
            ?? DffSkaAnimationAdmission.Check(document, source, token);
    }

    /// <summary>Copies every original influence slot without sorting, pruning or normalizing weights.</summary>
    /// <param name="skin">The admitted per-corner palette binding.</param>
    /// <param name="token">Cancels each source vertex before immutable ownership.</param>
    /// <returns>The existing four-slot Shared skin contract.</returns>
    internal static SceneSkinInfluences CopyInfluences(ModelSkinBinding skin, CancellationToken token)
    {
        var joints = new int[checked(skin.Influences.Length * 4)];
        var weights = new float[joints.Length];
        for (var vertex = 0; vertex < skin.Influences.Length; vertex++)
        {
            token.ThrowIfCancellationRequested();
            var value = skin.Influences[vertex];
            var offset = vertex * 4;
            joints[offset] = value.Joint0; joints[offset + 1] = value.Joint1;
            joints[offset + 2] = value.Joint2; joints[offset + 3] = value.Joint3;
            weights[offset] = value.Weight0; weights[offset + 1] = value.Weight1;
            weights[offset + 2] = value.Weight2; weights[offset + 3] = value.Weight3;
        }
        token.ThrowIfCancellationRequested();
        return new SceneSkinInfluences(4, joints, weights);
    }

    /// <summary>Appends each palette as a separate hierarchy, preserving source mesh and scene node indices.</summary>
    internal static (SceneNode[] Nodes, SceneDefinition[] Scenes, SceneSkin[] Skins) CreateHierarchy(
        ModelDocument document, SceneNode[] meshNodes, SceneDefinition[] scenes, CancellationToken token)
    {
        var nodes = new SceneNode[checked(meshNodes.Length + document.Skeletons.Sum(rig => rig.Bones.Count + 1))];
        for (var index = 0; index < meshNodes.Length; index++)
        {
            var mesh = meshNodes[index];
            // DFF's ordinary mesh has an implicit primary skin. Its alternate bind palettes supply explicit indices.
            nodes[index] = new SceneNode(mesh.Name, mesh.LocalTransform, mesh.Children, mesh.MeshIndex,
                skinIndex: mesh.MeshIndex.HasValue ? mesh.SkinIndex ?? 0 : null);
        }

        var roots = new int[document.Skeletons.Count];
        var skins = new SceneSkin[document.Skeletons.Count];
        var next = meshNodes.Length;
        for (var rig = 0; rig < skins.Length; rig++)
        {
            token.ThrowIfCancellationRequested();
            var skeleton = document.Skeletons[rig];
            roots[rig] = next;
            skins[rig] = AppendRig(skeleton, nodes, next, document.Animations.Count > 0, token);
            next += skeleton.Bones.Count + 1;
        }

        var definitions = scenes.Select(scene => new SceneDefinition(scene.Name, scene.RootNodeIndices.Concat(roots))).ToArray();
        token.ThrowIfCancellationRequested();
        return (nodes, definitions, skins);
    }

    private static SceneSkin AppendRig(ModelSkeleton skeleton, SceneNode[] nodes, int root, bool animated,
        CancellationToken token)
    {
        var firstJoint = root + 1;
        var children = new List<int>[skeleton.Bones.Count + 1];
        for (var index = 0; index < children.Length; index++)
        {
            children[index] = [];
        }
        for (var index = 0; index < skeleton.Bones.Count; index++)
        {
            children[skeleton.Bones[index].ParentIndex + 1].Add(firstJoint + index);
        }

        nodes[root] = new SceneNode(skeleton.Name + "_root", skeleton.RootTransform, children[0]);
        for (var index = 0; index < skeleton.Bones.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var bone = skeleton.Bones[index];
            var extras = string.Create(CultureInfo.InvariantCulture, $"{{\"neversoftNativeBoneId\":{bone.NativeChecksum}}}");
            if (!animated)
            {
                nodes[firstJoint + index] = new SceneNode(bone.Name, bone.LocalTransform, children[index + 1],
                    extrasJson: extras);
            }
            else
            {
                // Animated Q/T slots retain their source bind basis, including scale or shear.
                var slot = bone.LocalTransform;
                slot.Translation = Vector3.Zero;
                nodes[firstJoint + index] = new SceneNode(bone.Name,
                    new SceneLinearTrs(bone.LocalTransform.Translation, slot, Vector3.One), children[index + 1],
                    extrasJson: extras);
            }
        }
        return new SceneSkin(skeleton.Name, Enumerable.Range(firstJoint, skeleton.Bones.Count),
            skeleton.Bones.Select(static bone => bone.InverseBindMatrix), root);
    }
}
