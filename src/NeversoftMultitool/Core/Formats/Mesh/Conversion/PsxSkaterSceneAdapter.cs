// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Animation;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Lights a THPS1 or THPS2 PlayStation skater for inspection with its original player-select animation.</summary>
internal static class PsxSkaterSceneAdapter
{
    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = null;
        if (document.NativeSource is not PsxNativeSource { File: { Version: 4, IsSuperModel: true, HasHierarchy: true } } native ||
            document.SourceKind != ModelSourceKind.Psx || document.Skeletons.Count != 1 ||
            document.Skeletons[0].BindMode != ModelSkeletonBindMode.Standard || document.Skeletons[0].Bones.Count != 19 ||
            document.Nodes.Count != 1 || document.Nodes[0].MeshIndex != 0 || document.Meshes.Count != 1 ||
            document.Meshes[0].Primitives.Count == 0 || document.Animations.Count != 1 ||
            document.Animations[0].Name != PsxSkaterSelectPose.ClipName)
        {
            reason = "The original PlayStation skater and its character-select animation are required.";
            return false;
        }

        var bones = document.Skeletons[0].Bones;
        var animation = document.Animations[0];
        if (bones.Count(b => b.Name.EndsWith("_head", StringComparison.OrdinalIgnoreCase)) != 1 ||
            bones.Count(b => b.Name.EndsWith("_board", StringComparison.OrdinalIgnoreCase)) != 1 ||
            animation.NativePspPose is not null || animation.MorphChannel is not null || animation.Channels.Count == 0 ||
            animation.Channels.Any(c => c.SkeletonIndex != 0 || (uint)c.BoneIndex >= bones.Count ||
                c.Interpolation is not (ModelAnimationInterpolation.Step or ModelAnimationInterpolation.Linear)) ||
            document.VisibilityGroups.Count != 0 || document.PerspectiveCameras.Count != 0 ||
            document.NativeMetadata.Count != 0 || document.Nodes[0].NativeMetadata.Count != 0 ||
            document.Meshes[0].NativeMetadata.Count != 0 || native.File.ColourPulses.Count != 0)
        {
            reason = "The skater needs a named head and board, ordinary skeletal channels, and supported source effects.";
            return false;
        }

        return PsxCharacterSceneAdapter.TryBuild(document, native, identity, withClips: true, out scene, out reason, token);
    }

    /// <summary>Material ordinals requiring stock display-RGB averaging over an opaque backing in this inspection scene.</summary>
    internal static int[] DisplayBlendMaterials(SharedModelDocument scene) => PsxCharacterSceneAdapter.DisplayBlendMaterials(scene);
}
