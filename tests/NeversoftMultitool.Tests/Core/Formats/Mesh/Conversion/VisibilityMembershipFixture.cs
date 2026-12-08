// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Synthetic PS1 documents whose visibility groups list their member nodes. The hidden content comes first in
///     every list, so everything a writer keeps changes index when the hidden content is left out.
/// </summary>
internal static class VisibilityMembershipFixture
{
    internal const string HiddenGroup = "fixture.hidden";
    internal const string ShownGroup = "fixture.shown";

    /// <summary>
    ///     Two skinned parts, each with its own texture, material, skeleton and clip: "hidden_*" listed by
    ///     <see cref="HiddenGroup" /> and "shown_*" listed by <see cref="ShownGroup" />.
    /// </summary>
    /// <param name="hiddenOn">The state of <see cref="HiddenGroup" />.</param>
    /// <param name="shownOn">The state of <see cref="ShownGroup" />.</param>
    /// <param name="withMembers">False leaves both groups parse options, without member nodes.</param>
    internal static ModelDocument TwoSkinnedParts(bool hiddenOn, bool shownOn = true, bool withMembers = true)
    {
        var document = new ModelDocument { Name = "membership", SourceKind = ModelSourceKind.Psx };
        AddSkinnedPart(document, "hidden");
        AddSkinnedPart(document, "shown");
        document.Scenes.Add(new ModelScene { Name = "membership" });
        document.Scenes[0].RootNodeIndices.AddRange([0, 1]);
        document.VisibilityGroups.Add(Group(HiddenGroup, hiddenOn, withMembers ? new[] { 0 } : null));
        document.VisibilityGroups.Add(Group(ShownGroup, shownOn, withMembers ? new[] { 1 } : null));
        document.TriangleCount = 2;
        return document;
    }

    /// <summary>
    ///     A rigid "hidden_mesh" on node 0, listed by <see cref="HiddenGroup" /> (off), whose child node 1 draws
    ///     "shown_mesh" and is listed by <see cref="ShownGroup" /> (on). Only node 0 is a scene root.
    /// </summary>
    internal static ModelDocument HiddenParentWithShownChild()
    {
        var document = new ModelDocument { Name = "nested", SourceKind = ModelSourceKind.Psx };
        document.Meshes.Add(Triangle("hidden_mesh", -1, null));
        document.Meshes.Add(Triangle("shown_mesh", -1, null));
        var parent = new ModelNode { Name = "hidden_parent", MeshIndex = 0 };
        parent.ChildNodeIndices.Add(1);
        document.Nodes.Add(parent);
        document.Nodes.Add(new ModelNode
        {
            Name = "shown_child",
            MeshIndex = 1,
            Transform = Matrix4x4.CreateTranslation(0f, 2f, 0f)
        });
        document.Scenes.Add(new ModelScene { Name = "nested" });
        document.Scenes[0].RootNodeIndices.Add(0);
        document.VisibilityGroups.Add(Group(HiddenGroup, false, [0]));
        document.VisibilityGroups.Add(Group(ShownGroup, true, [1]));
        document.TriangleCount = 2;
        return document;
    }

    /// <summary>Adds a skeleton no mesh binds, "free_rig", with its own clip "free_clip".</summary>
    internal static void AddFreeSkeleton(ModelDocument document)
    {
        var skeleton = new ModelSkeleton { Name = "free_rig" };
        skeleton.Bones.Add(new ModelBone { Name = "free_bone" });
        document.Skeletons.Add(skeleton);
        document.Animations.Add(Clip("free_clip", document.Skeletons.Count - 1));
    }

    /// <summary>A visibility group with the given state and member nodes.</summary>
    internal static ModelVisibilityGroup Group(string id, bool isEnabled, IReadOnlyList<int>? members,
        string? parentGroupId = null) => new()
        {
            Id = id,
            Label = id,
            DefaultEnabled = true,
            IsEnabled = isEnabled,
            Source = ModelVisibilityGroupSource.TriggerCondition,
            SourceReference = "fixture",
            MemberNodeIndices = members,
            ParentGroupId = parentGroupId
        };

    /// <summary>A one-triangle mesh with the given material and optional single-bone skin.</summary>
    internal static ModelMesh Triangle(string name, int materialIndex, int? skeletonIndex)
    {
        var mesh = new ModelMesh { Name = name };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = name,
            MaterialIndex = materialIndex,
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ],
            Indices = [0, 1, 2],
            Skin = skeletonIndex is { } skeleton
                ? new ModelSkinBinding
                {
                    SkeletonIndex = skeleton,
                    Influences =
                    [
                        ModelBoneInfluences.Single(0),
                        ModelBoneInfluences.Single(0),
                        ModelBoneInfluences.Single(0)
                    ]
                }
                : null
        });
        return mesh;
    }

    private static void AddSkinnedPart(ModelDocument document, string prefix)
    {
        document.Textures.Add(new ModelTexture { Name = $"{prefix}_texture" });
        document.Materials.Add(new RenderMaterial
        {
            Name = $"{prefix}_material",
            TextureIndex = document.Textures.Count - 1
        });
        var skeleton = new ModelSkeleton { Name = $"{prefix}_rig" };
        skeleton.Bones.Add(new ModelBone { Name = $"{prefix}_bone" });
        document.Skeletons.Add(skeleton);
        document.Meshes.Add(Triangle($"{prefix}_mesh", document.Materials.Count - 1, document.Skeletons.Count - 1));
        document.Nodes.Add(new ModelNode { Name = $"{prefix}_node", MeshIndex = document.Meshes.Count - 1 });
        document.Animations.Add(Clip($"{prefix}_clip", document.Skeletons.Count - 1));
    }

    private static ModelAnimation Clip(string name, int skeletonIndex)
    {
        var half = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f);
        var animation = new ModelAnimation { Name = name };
        animation.Channels.Add(new ModelAnimationChannel
        {
            SkeletonIndex = skeletonIndex,
            BoneIndex = 0,
            Property = ModelAnimationProperty.Rotation,
            Times = [0f, 1f],
            Values = [0f, 0f, 0f, 1f, half.X, half.Y, half.Z, half.W]
        });
        return animation;
    }
}
