// SPDX-License-Identifier: 0BSD

using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies already interpreted neutral scene data without applying a format admission policy.</summary>
internal static class NeutralSceneCopy
{
    /// <summary>Copies a single skeleton's linear TRS channels using the decoded duration, including its final hold.</summary>
    internal static SceneAnimation BoneAnimation(ModelAnimation clip, int firstJoint, float duration, CancellationToken token)
        => BoneAnimation(clip, [firstJoint], duration, token);

    /// <summary>Each rig occupies its own contiguous joint-node range in the shared scene hierarchy.</summary>
    internal static SceneAnimation BoneAnimation(ModelAnimation clip, IReadOnlyList<int> firstJoints, float duration,
        CancellationToken token)
    {
        var tracks = new List<SceneTransformTrack>(clip.Channels.Count);
        foreach (var channel in clip.Channels)
        {
            token.ThrowIfCancellationRequested();
            var property = channel.Property switch
            {
                ModelAnimationProperty.Rotation => SceneTransformProperty.Rotation,
                ModelAnimationProperty.Translation => SceneTransformProperty.Translation,
                ModelAnimationProperty.Scale => SceneTransformProperty.Scale,
                _ => throw new InvalidDataException("Unknown bone animation channel.")
            };
            var joint = firstJoints[channel.SkeletonIndex] + channel.BoneIndex;
            tracks.Add(new SceneTransformTrack(joint, property, channel.Times, channel.Values,
                SceneInterpolation.Linear));
        }
        return new SceneAnimation(clip.Name, [], transformTracks: tracks, durationSeconds: duration);
    }

    internal static SceneAlphaMode Alpha(ModelAlphaMode mode) => mode switch
    {
        ModelAlphaMode.Opaque => SceneAlphaMode.Opaque,
        ModelAlphaMode.Mask => SceneAlphaMode.Mask,
        ModelAlphaMode.Blend => SceneAlphaMode.Blend,
        _ => throw new InvalidDataException("Unsupported material alpha mode.")
    };

    /// <summary>Copies prepared PNG occurrences and, when requested, their existing sampling declarations.</summary>
    /// <param name="document">The borrowed document whose image order and checksums remain authoritative.</param>
    /// <param name="includeSamplers">False when a format supplies separate per-material sampler declarations.</param>
    /// <param name="token">Cancels between original texture occurrences.</param>
    /// <returns>Independent image and sampler lists preserving the existing image-to-sampler index relation.</returns>
    internal static (List<SceneImage> Images, List<SceneSampler> Samplers) ImagesAndSamplers(
        ModelDocument document, bool includeSamplers, CancellationToken token,
        IReadOnlyDictionary<uint, Ps3BcMipChain>? authoredMips = null)
    {
        var images = new List<SceneImage>(document.Textures.Count);
        var samplers = new List<SceneSampler>(document.Textures.Count);
        foreach (var texture in document.Textures)
        {
            token.ThrowIfCancellationRequested();
            var extras = texture.NativeChecksum is { } checksum
                ? SceneJson.Serialize(new JsonObject { ["neversoftNativeChecksum"] = checksum }) : null;
            var lowerMips = texture.AuthoredLowerMips;
            if ((lowerMips is null || lowerMips.Count == 0) && texture.NativeChecksum is { } key
                && texture.PngBytes is { Length: > 0 })
            {
                lowerMips = authoredMips?.GetValueOrDefault(key)?.Decode(token);
            }
            images.Add(new SceneImage(texture.Name, texture.PngBytes, extras, lowerMips));
            if (includeSamplers)
            {
                var filter = texture.NearestFilter ? SceneTextureFilter.Nearest : SceneTextureFilter.Automatic;
                samplers.Add(new SceneSampler(Wrap(texture.WrapU), Wrap(texture.WrapV), filter, filter));
            }
        }
        return (images, samplers);
    }

    /// <summary>Copies every corner in original order, applying only a caller's existing optional normal smoothing.</summary>
    /// <param name="primitive">The borrowed complete vertex domain.</param>
    /// <param name="primitiveIndex">Original primitive ordinal used by the optional smoothing lookup.</param>
    /// <param name="smoothing">An already prepared DDM/DFF preview normal policy, or null for exact source normals.</param>
    /// <param name="token">Cancels bounded batches while the destination snapshots the lazy sequence.</param>
    /// <returns>Position, normal, color and UV values without welding, coordinate conversion or index changes.</returns>
    internal static IEnumerable<SceneVertex> Vertices(ModelPrimitive primitive, int primitiveIndex,
        DdmNormalSmoothing? smoothing, CancellationToken token)
    {
        for (var index = 0; index < primitive.Vertices.Length; index++)
        {
            if ((index & 1023) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            var vertex = primitive.Vertices[index];
            var normal = smoothing is not null && smoothing.TryGetNormal(primitiveIndex, vertex.Position, out var smoothed)
                ? smoothed : vertex.Normal;
            yield return new SceneVertex(vertex.Position, normal, vertex.Color, vertex.TexCoord);
        }
    }

    /// <summary>Preserves authored roots and computes topological roots only when no scenes were supplied.</summary>
    /// <param name="document">The borrowed original node and scene index domains.</param>
    /// <returns>Owned scene definitions without deduplicating authored root occurrences.</returns>
    internal static SceneDefinition[] Scenes(ModelDocument document)
    {
        if (document.Scenes.Count > 0)
        {
            return document.Scenes.Select(static scene => new SceneDefinition(scene.Name, scene.RootNodeIndices)).ToArray();
        }
        var children = document.Nodes.SelectMany(static node => node.ChildNodeIndices).ToHashSet();
        return [new SceneDefinition(document.Name, Enumerable.Range(0, document.Nodes.Count).Where(index => !children.Contains(index)))];
    }

    /// <summary>Retains the existing portable texture-wrap declaration and rejects unknown values.</summary>
    /// <param name="wrap">The already interpreted source wrap mode.</param>
    /// <returns>The corresponding Shared declaration without changing sampling defaults.</returns>
    private static SceneTextureWrap Wrap(ModelTextureWrap wrap) => wrap switch
    {
        ModelTextureWrap.Repeat => SceneTextureWrap.Repeat,
        ModelTextureWrap.ClampToEdge => SceneTextureWrap.ClampToEdge,
        ModelTextureWrap.MirroredRepeat => SceneTextureWrap.MirroredRepeat,
        _ => throw new InvalidDataException("Unsupported DDM texture wrapping.")
    };
}
