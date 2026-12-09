// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits a PlayStation figure with clips that play in the native view, leaving out by name what it cannot draw.</summary>
/// <remarks>
///     <para>
///         The gates are the still picture's (<see cref="PsxCharacterSceneAdapter.TryAdaptRest" />) without its one-clip
///         limit. Each clip plays as the parse wrote it: a PlayStation file's clips hold whole frames, one per 30 Hz tick
///         (<see cref="PsxClipFrames" />).
///     </para>
///     <para>
///         Surfaces show their stored texels and colours, since no build passes a character's region to the wibble or
///         pulse routine. A figure the game draws unlit stays unlit (<see cref="PsxCharacterSceneAdapter.DrawsUnlit" />).
///         The parts a spline boss's code builds every frame are drawn as it builds them (owner, December 8, 2026):
///         Doctor Octopus's camera-facing tentacle ribbons and claws and Scorpion's tail, whose last ring rides his hook,
///         an ordinary animated part. Scorpion's trail, drawn only while he attacks, is named in the Not drawn list.
///     </para>
/// </remarks>
internal static class PsxCharacterClipAdmission
{
    /// <summary>Adapts a parsed character and its clips for the native view.</summary>
    /// <param name="document">The parser's output for one character file, with one clip or more.</param>
    /// <param name="identity">The exact source identity carried by the scene.</param>
    /// <param name="fileName">The model file's name, such as <c>henchman.psx</c>.</param>
    /// <param name="scene">The adapted scene.</param>
    /// <param name="notDrawn">The parts left out by name; empty when everything is drawn.</param>
    /// <param name="reason">Why the character is not adapted.</param>
    /// <param name="token">Cancels between meshes, faces, materials, primitives and joints.</param>
    /// <returns>Whether the character was adapted.</returns>
    internal static bool TryAdaptClips(ModelDocument document, string identity, string fileName,
        [NotNullWhen(true)] out SharedModelDocument? scene, out IReadOnlyList<string> notDrawn, out string? reason,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        ArgumentNullException.ThrowIfNull(fileName);
        token.ThrowIfCancellationRequested();
        scene = null;
        notDrawn = [];
        if (document.NativeSource is not PsxNativeSource { File: { Version: 3 or 4, IsSuperModel: true } } native ||
            document.SourceKind != ModelSourceKind.Psx || document.Skeletons.Count != 1 ||
            document.Skeletons[0].BindMode != ModelSkeletonBindMode.Standard || document.Skeletons[0].Bones.Count == 0 ||
            document.Nodes.Count != 1 || document.Nodes[0].MeshIndex != 0 || document.Meshes.Count != 1 ||
            document.Meshes[0].Primitives.Count == 0)
        {
            reason = "A PlayStation character needs its parts on one skeleton and one mesh bound to it.";
            return false;
        }
        if (document.PerspectiveCameras.Count != 0 || document.NativeMetadata.Count != 0 ||
            document.Nodes[0].NativeMetadata.Count != 0 || document.Meshes[0].NativeMetadata.Count != 0)
        {
            reason = "This character declares source effects that the native view does not draw.";
            return false;
        }
        if (document.Animations.Count == 0)
        {
            reason = "The character has no clip to play.";
            return false;
        }
        if (FirstInexactAnimatedBind(document, token) is { } bone)
        {
            reason = $"The animated part {bone} has no exact rest transform to play its clip from.";
            return false;
        }
        return PsxCharacterSceneAdapter.TryBuildScene(document, native, identity, copyClips: true, clockRuns: true,
            PsxCharacterSceneAdapter.DrawsUnlit(native, fileName), out scene, out notDrawn, out reason, token);
    }

    /// <summary>
    ///     The first part a clip moves whose rest transform cannot be split exactly into translation, rotation and scale,
    ///     which the native hierarchy needs to play it.
    /// </summary>
    /// <param name="document">The checked character document.</param>
    /// <param name="token">Cancels between channels.</param>
    /// <returns>The part's name, or null when every animated part is exact.</returns>
    private static string? FirstInexactAnimatedBind(ModelDocument document, CancellationToken token)
    {
        var skeleton = document.Skeletons[0];
        foreach (var channel in document.Animations.SelectMany(static animation => animation.Channels))
        {
            token.ThrowIfCancellationRequested();
            if (channel.SkeletonIndex == 0 && (uint)channel.BoneIndex < (uint)skeleton.Bones.Count &&
                !PsxV6SceneAdapter.TryExactComponents(skeleton.Bones[channel.BoneIndex].LocalTransform, out _))
            {
                return skeleton.Bones[channel.BoneIndex].Name;
            }
        }
        return null;
    }
}
