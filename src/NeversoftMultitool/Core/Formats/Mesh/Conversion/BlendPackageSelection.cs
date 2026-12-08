// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Chooses what a Blender package holds of a <see cref="ModelDocument" /> under the document's own visibility
///     group states (<see cref="ModelShownContent" />): the shown nodes, with hidden ancestors of shown nodes kept as
///     mesh-less nodes so the hierarchy holds; the meshes shown nodes draw; the skeletons shown meshes bind, plus
///     skeletons no drawn mesh binds; the animation content of kept skeletons and meshes; the cameras of kept
///     skeletons; and the materials and textures kept meshes use. Every kept list keeps its source order and every
///     index is renumbered to it, so the package names only what it holds.
/// </summary>
/// <remarks>
///     A document without member groups is returned as the same instance, so its package is written exactly as
///     before. The selected document carries no visibility groups: the selection has been applied.
/// </remarks>
internal static class BlendPackageSelection
{
    /// <summary>Returns the document the package writer should write.</summary>
    /// <param name="document">The document to export.</param>
    /// <returns>The same document when it has no member groups, otherwise a renumbered copy of what is shown.</returns>
    /// <exception cref="NotSupportedException">
    ///     A document that is not PS1 has member groups: other sources carry native data that holds document indices
    ///     this selection does not renumber.
    /// </exception>
    internal static ModelDocument Select(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var shown = ModelShownContent.FromDocument(document);
        if (!shown.HasMembers)
        {
            return document;
        }

        if (document.SourceKind != ModelSourceKind.Psx)
        {
            throw new NotSupportedException(
                $"Visibility membership is filtered for PS1 documents only; a {document.SourceKind} document " +
                "can hold native data whose indices the Blender selection does not renumber.");
        }

        var keptNodes = KeptNodes(document, shown);
        var meshMap = Compact(document.Meshes.Count, shown.IsMeshShown);
        var usedMaterials = new bool[document.Materials.Count];
        for (var meshIndex = 0; meshIndex < document.Meshes.Count; meshIndex++)
        {
            if (meshMap[meshIndex] < 0)
            {
                continue;
            }

            foreach (var primitive in document.Meshes[meshIndex].Primitives)
            {
                if ((uint)primitive.MaterialIndex < (uint)usedMaterials.Length)
                {
                    usedMaterials[primitive.MaterialIndex] = true;
                }
            }
        }

        var materialMap = Compact(document.Materials.Count, index => usedMaterials[index]);
        var usedTextures = new bool[document.Textures.Count];
        for (var materialIndex = 0; materialIndex < document.Materials.Count; materialIndex++)
        {
            if (materialMap[materialIndex] >= 0 &&
                document.Materials[materialIndex].TextureIndex is { } textureIndex &&
                (uint)textureIndex < (uint)usedTextures.Length)
            {
                usedTextures[textureIndex] = true;
            }
        }

        var textureMap = Compact(document.Textures.Count, index => usedTextures[index]);
        var skeletonMap = Compact(document.Skeletons.Count, shown.IsSkeletonShown);
        var nodeMap = Compact(document.Nodes.Count, index => keptNodes[index]);

        var selected = new ModelDocument
        {
            Name = document.Name,
            PreserveVertexNormals = document.PreserveVertexNormals,
            SourceKind = document.SourceKind,
            NativeSource = document.NativeSource
        };
        selected.Textures.AddRange(document.Textures.Where((_, index) => textureMap[index] >= 0));
        selected.Materials.AddRange(document.Materials
            .Where((_, index) => materialMap[index] >= 0)
            .Select(material => SelectMaterial(material, textureMap)));
        selected.Meshes.AddRange(document.Meshes
            .Where((_, index) => meshMap[index] >= 0)
            .Select(mesh => SelectMesh(mesh, materialMap, skeletonMap)));
        selected.Skeletons.AddRange(document.Skeletons.Where((_, index) => skeletonMap[index] >= 0));
        for (var nodeIndex = 0; nodeIndex < document.Nodes.Count; nodeIndex++)
        {
            if (nodeMap[nodeIndex] < 0)
            {
                continue;
            }

            var node = document.Nodes[nodeIndex];
            var isShown = shown.IsNodeShown(nodeIndex);
            selected.Nodes.Add(SelectNode(node, isShown, nodeMap, meshMap));
            if (isShown && node.MeshIndex is { } meshIndex && (uint)meshIndex < (uint)document.Meshes.Count)
            {
                selected.TriangleCount += document.Meshes[meshIndex].Primitives
                    .Sum(static primitive => primitive.TriangleCount);
            }
        }

        foreach (var scene in document.Scenes)
        {
            var copy = new ModelScene { Name = scene.Name };
            copy.RootNodeIndices.AddRange(scene.RootNodeIndices
                .Where(root => Keeps(nodeMap, root))
                .Select(root => Renumber(nodeMap, root)));
            selected.Scenes.Add(copy);
        }

        selected.PerspectiveCameras.AddRange(document.PerspectiveCameras
            .Where(camera => Keeps(skeletonMap, camera.SkeletonIndex))
            .Select(camera => SelectCamera(camera, skeletonMap)));
        foreach (var animation in document.Animations)
        {
            if (SelectAnimation(animation, skeletonMap, meshMap) is { } kept)
            {
                selected.Animations.Add(kept);
            }
        }

        selected.NativeMetadata.AddRange(document.NativeMetadata);
        return selected;
    }

    /// <summary>Marks every shown node and every ancestor of a shown node.</summary>
    private static bool[] KeptNodes(ModelDocument document, ModelShownContent shown)
    {
        var parents = ModelVisibilityMembership.NodeParents(document);
        var kept = new bool[document.Nodes.Count];
        for (var nodeIndex = 0; nodeIndex < kept.Length; nodeIndex++)
        {
            if (!shown.IsNodeShown(nodeIndex))
            {
                continue;
            }

            for (var at = nodeIndex; at >= 0 && !kept[at]; at = parents[at])
            {
                kept[at] = true;
            }
        }

        return kept;
    }

    /// <summary>Numbers the kept entries of a list in order; a left-out entry maps to -1.</summary>
    private static int[] Compact(int count, Func<int, bool> keep)
    {
        var map = new int[count];
        var next = 0;
        for (var index = 0; index < count; index++)
        {
            map[index] = keep(index) ? next++ : -1;
        }

        return map;
    }

    /// <summary>
    ///     Whether a reference survives: an index inside the list survives with its entry, and an index outside the
    ///     list was already invalid and is carried unchanged.
    /// </summary>
    private static bool Keeps(int[] map, int index) => (uint)index >= (uint)map.Length || map[index] >= 0;

    /// <summary>
    ///     Renumbers a surviving reference. An index outside the list stays outside it, because no list grows.
    /// </summary>
    /// <exception cref="InvalidOperationException">The reference names an entry that was left out.</exception>
    private static int Renumber(int[] map, int index)
    {
        if ((uint)index >= (uint)map.Length)
        {
            return index;
        }

        return map[index] >= 0
            ? map[index]
            : throw new InvalidOperationException("A kept Blender package entry refers to an entry that was left out.");
    }

    /// <summary>Returns the material, or a copy when its texture slot is renumbered.</summary>
    private static RenderMaterial SelectMaterial(RenderMaterial material, int[] textureMap)
    {
        if (material.TextureIndex is not { } textureIndex)
        {
            return material;
        }

        var renumbered = Renumber(textureMap, textureIndex);
        return renumbered == textureIndex ? material : material.WithTextureIndex(renumbered);
    }

    /// <summary>Returns the mesh, or a copy whose draws name the renumbered materials and skeletons.</summary>
    private static ModelMesh SelectMesh(ModelMesh mesh, int[] materialMap, int[] skeletonMap)
    {
        ModelPrimitive[]? primitives = null;
        for (var index = 0; index < mesh.Primitives.Count; index++)
        {
            var source = mesh.Primitives[index];
            var draw = source;
            var materialIndex = Renumber(materialMap, source.MaterialIndex);
            if (materialIndex != source.MaterialIndex)
            {
                draw = draw.WithMaterialIndex(materialIndex);
            }

            if (source.Skin is { } skin)
            {
                // A kept mesh is drawn by a shown node, so every skeleton it binds is kept.
                var skeletonIndex = Renumber(skeletonMap, skin.SkeletonIndex);
                if (skeletonIndex != skin.SkeletonIndex)
                {
                    draw = draw.WithSkin(new ModelSkinBinding
                    {
                        SkeletonIndex = skeletonIndex,
                        Influences = skin.Influences,
                        InverseBindMatrices = skin.InverseBindMatrices
                    });
                }
            }

            if (!ReferenceEquals(draw, source))
            {
                primitives ??= mesh.Primitives.ToArray();
                primitives[index] = draw;
            }
        }

        if (primitives is null)
        {
            return mesh;
        }

        var copy = new ModelMesh { Name = mesh.Name };
        copy.Primitives.AddRange(primitives);
        copy.NativeMetadata.AddRange(mesh.NativeMetadata);
        return copy;
    }

    /// <summary>Copies a kept node; a hidden node kept only as an ancestor of shown nodes loses its mesh.</summary>
    private static ModelNode SelectNode(ModelNode node, bool isShown, int[] nodeMap, int[] meshMap)
    {
        var copy = new ModelNode
        {
            Name = node.Name,
            MeshIndex = isShown && node.MeshIndex is { } meshIndex ? (int?)Renumber(meshMap, meshIndex) : null,
            Transform = node.Transform
        };
        copy.ChildNodeIndices.AddRange(node.ChildNodeIndices
            .Where(child => Keeps(nodeMap, child))
            .Select(child => Renumber(nodeMap, child)));
        copy.NativeMetadata.AddRange(node.NativeMetadata);
        return copy;
    }

    /// <summary>Returns the camera, or a copy on the renumbered skeleton.</summary>
    private static ModelPerspectiveCamera SelectCamera(ModelPerspectiveCamera camera, int[] skeletonMap)
    {
        var skeletonIndex = Renumber(skeletonMap, camera.SkeletonIndex);
        return skeletonIndex == camera.SkeletonIndex
            ? camera
            : new ModelPerspectiveCamera
            {
                Name = camera.Name,
                SkeletonIndex = skeletonIndex,
                BoneIndex = camera.BoneIndex,
                AspectRatio = camera.AspectRatio,
                VerticalFieldOfViewRadians = camera.VerticalFieldOfViewRadians,
                ZNear = camera.ZNear,
                ZFar = camera.ZFar
            };
    }

    /// <summary>
    ///     Keeps the channels, joint samples and pose of kept skeletons and the morph track of a kept mesh. A clip that
    ///     loses everything it had is left out; a clip that had nothing is kept as it was.
    /// </summary>
    private static ModelAnimation? SelectAnimation(ModelAnimation animation, int[] skeletonMap, int[] meshMap)
    {
        var changed = false;
        var channels = new List<ModelAnimationChannel>(animation.Channels.Count);
        foreach (var channel in animation.Channels)
        {
            if (!Keeps(skeletonMap, channel.SkeletonIndex))
            {
                changed = true;
                continue;
            }

            var kept = SelectChannel(channel, skeletonMap);
            changed |= !ReferenceEquals(kept, channel);
            channels.Add(kept);
        }

        var samples = new List<ModelJointMatrixSamples>(animation.NdsSelectionSamples.Count);
        foreach (var sample in animation.NdsSelectionSamples)
        {
            if (!Keeps(skeletonMap, sample.SkeletonIndex))
            {
                changed = true;
                continue;
            }

            var skeletonIndex = Renumber(skeletonMap, sample.SkeletonIndex);
            changed |= skeletonIndex != sample.SkeletonIndex;
            samples.Add(skeletonIndex == sample.SkeletonIndex ? sample : sample with { SkeletonIndex = skeletonIndex });
        }

        var keepsPose = animation.NativePspPose is not null && Keeps(skeletonMap, animation.NativePspSkeletonIndex);
        var pose = keepsPose ? animation.NativePspPose : null;
        var poseSkeleton = keepsPose
            ? Renumber(skeletonMap, animation.NativePspSkeletonIndex)
            : animation.NativePspSkeletonIndex;
        changed |= !ReferenceEquals(pose, animation.NativePspPose) || poseSkeleton != animation.NativePspSkeletonIndex;

        ModelMorphChannel? morph = null;
        if (animation.MorphChannel is { } source && Keeps(meshMap, source.MeshIndex))
        {
            morph = SelectMorph(source, meshMap);
        }

        changed |= !ReferenceEquals(morph, animation.MorphChannel);

        var had = animation.Channels.Count != 0 || animation.NdsSelectionSamples.Count != 0 ||
                  animation.NativePspPose is not null || animation.MorphChannel is not null;
        var has = channels.Count != 0 || samples.Count != 0 || pose is not null || morph is not null;
        if (had && !has)
        {
            return null;
        }

        if (!changed)
        {
            return animation;
        }

        var copy = new ModelAnimation
        {
            Name = animation.Name,
            WholeFrames = animation.WholeFrames,
            NativePspPose = pose,
            NativePspSkeletonIndex = poseSkeleton,
            MorphChannel = morph
        };
        copy.Channels.AddRange(channels);
        copy.NdsSelectionSamples.AddRange(samples);
        return copy;
    }

    /// <summary>Returns the channel, or a copy on the renumbered skeleton.</summary>
    private static ModelAnimationChannel SelectChannel(ModelAnimationChannel channel, int[] skeletonMap)
    {
        var skeletonIndex = Renumber(skeletonMap, channel.SkeletonIndex);
        return skeletonIndex == channel.SkeletonIndex
            ? channel
            : new ModelAnimationChannel
            {
                SkeletonIndex = skeletonIndex,
                BoneIndex = channel.BoneIndex,
                Property = channel.Property,
                Times = channel.Times,
                Values = channel.Values,
                Interpolation = channel.Interpolation
            };
    }

    /// <summary>Returns the morph track, or a copy on the renumbered mesh.</summary>
    private static ModelMorphChannel SelectMorph(ModelMorphChannel channel, int[] meshMap)
    {
        var meshIndex = Renumber(meshMap, channel.MeshIndex);
        return meshIndex == channel.MeshIndex
            ? channel
            : new ModelMorphChannel
            {
                MeshIndex = meshIndex,
                TargetCount = channel.TargetCount,
                Times = channel.Times,
                Weights = channel.Weights,
                Interpolation = channel.Interpolation
            };
    }
}
