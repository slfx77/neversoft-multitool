// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that the GLB writer emits what the document's own visibility group states show.</summary>
public sealed class GltfVisibilityMembershipTests
{
    /// <summary>
    ///     A hidden skinned part leaves no mesh, skin, joint or clip behind: SceneBuilder writes only the joint trees
    ///     an emitted instance reaches, so the hidden skeleton's channels are not written and every channel left
    ///     targets the shown skeleton's joint.
    /// </summary>
    [Fact]
    public void AHiddenPartLeavesNoMeshSkeletonOrChannel()
    {
        var model = Build(VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false), out var triangles);

        Assert.Equal(1, triangles);
        Assert.Equal(new[] { "shown_mesh" }, model.LogicalMeshes.Select(static mesh => mesh.Name));
        var skin = Assert.Single(model.LogicalSkins);
        Assert.Equal(new[] { "shown_bone" }, skin.Joints.Select(static joint => joint.Name));
        Assert.DoesNotContain(model.LogicalNodes, static node => node.Name is "hidden_bone" or "hidden_rig_root");
        var clip = Assert.Single(model.LogicalAnimations);
        Assert.Equal("shown_clip", clip.Name);
        Assert.NotEmpty(clip.Channels);
        Assert.All(clip.Channels, static channel => Assert.Equal("shown_bone", channel.TargetNode.Name));
    }

    /// <summary>
    ///     When the groups hide every mesh and every skeleton, no GLB is built even though the document holds clips,
    ///     as the Blender package writer refuses the same document.
    /// </summary>
    [Fact]
    public void NothingIsWrittenWhenTheGroupsHideEverything()
    {
        var document = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false, shownOn: false);

        var (bytes, triangles) = new GltfModelExporter().BuildGlbBytes(document);

        Assert.NotEmpty(document.Animations);
        Assert.Null(bytes);
        Assert.Equal(0, triangles);
    }

    /// <summary>With both groups on, both parts and both clips are written.</summary>
    [Fact]
    public void BothPartsAreWrittenWhileBothGroupsAreOn()
    {
        var model = Build(VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: true), out var triangles);

        Assert.Equal(2, triangles);
        Assert.Equal(new[] { "hidden_mesh", "shown_mesh" },
            model.LogicalMeshes.Select(static mesh => mesh.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "hidden_clip", "shown_clip" },
            model.LogicalAnimations.Select(static clip => clip.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>
    ///     With every mesh hidden the skeleton-only path publishes only a skeleton no mesh binds; skeletons that only
    ///     hidden meshes bind, and their clips, stay out.
    /// </summary>
    [Fact]
    public void TheSkeletonOnlyPathKeepsOnlySkeletonsNoHiddenMeshBinds()
    {
        var document = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false, shownOn: false);
        VisibilityMembershipFixture.AddFreeSkeleton(document);

        var model = Build(document, out var triangles);

        Assert.Equal(0, triangles);
        Assert.Empty(model.LogicalMeshes);
        Assert.Contains(model.LogicalNodes, static node => node.Name == "free_bone");
        Assert.DoesNotContain(model.LogicalNodes, static node => node.Name is "hidden_bone" or "shown_bone");
        var clip = Assert.Single(model.LogicalAnimations);
        Assert.Equal("free_clip", clip.Name);
    }

    /// <summary>A hidden parent's mesh is left out while its listed, shown child is still written.</summary>
    [Fact]
    public void AShownChildUnderAHiddenParentIsWritten()
    {
        var model = Build(VisibilityMembershipFixture.HiddenParentWithShownChild(), out var triangles);

        Assert.Equal(1, triangles);
        Assert.Equal(new[] { "shown_mesh" }, model.LogicalMeshes.Select(static mesh => mesh.Name));
    }

    /// <summary>
    ///     Groups without member nodes are parse options and filter nothing: the GLB is byte for byte the one written
    ///     for the same document without any groups, whatever their states. Both runs use the current writer, so this
    ///     does not compare with the bytes written before membership existed; that rests on every new condition
    ///     reducing to the old one when the document has no member groups.
    /// </summary>
    [Fact]
    public void GroupsWithoutMembersLeaveTheGlbUnchanged()
    {
        var withGroups = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false, shownOn: false, withMembers: false);
        var withoutGroups = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false, shownOn: false, withMembers: false);
        withoutGroups.VisibilityGroups.Clear();

        var (groupBytes, groupTriangles) = new GltfModelExporter().BuildGlbBytes(withGroups);
        var (plainBytes, plainTriangles) = new GltfModelExporter().BuildGlbBytes(withoutGroups);

        Assert.NotNull(groupBytes);
        Assert.Equal(2, groupTriangles);
        Assert.Equal(plainTriangles, groupTriangles);
        Assert.Equal(plainBytes, groupBytes);
    }

    private static ModelRoot Build(ModelDocument document, out int triangles)
    {
        var (bytes, count) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.NotNull(bytes);
        triangles = count;
        using var stream = new MemoryStream(bytes, false);
        return ModelRoot.ReadGLB(stream);
    }
}
