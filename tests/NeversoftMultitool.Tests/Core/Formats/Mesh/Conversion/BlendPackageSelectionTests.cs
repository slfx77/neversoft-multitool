// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that the Blender package holds what the document's own visibility group states show.</summary>
public sealed class BlendPackageSelectionTests
{
    /// <summary>
    ///     A hidden skinned part leaves no node, mesh, material, texture, skeleton or clip in the package, and every
    ///     index the manifest holds names an entry of the package.
    /// </summary>
    [Fact]
    public void AHiddenPartLeavesNothingAndEveryIndexIsRenumbered()
    {
        var package = Write(VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false));
        var root = package.Manifest;

        Assert.Equal(new[] { "shown_node" }, Names(root, "Nodes"));
        Assert.Equal(new[] { "shown_mesh" }, Names(root, "Meshes"));
        Assert.Equal(new[] { "shown_material" }, Names(root, "Materials"));
        Assert.Equal(new[] { "shown_texture" }, Names(root, "Textures"));
        Assert.Equal(new[] { "shown_rig" }, Names(root, "Skeletons"));
        Assert.Equal(new[] { "shown_clip" }, Names(root, "Animations"));

        var node = Assert.Single(root.GetProperty("Nodes").EnumerateArray());
        Assert.Equal(0, node.GetProperty("MeshIndex").GetInt32());
        var primitive = Assert.Single(root.GetProperty("Meshes")[0].GetProperty("Primitives").EnumerateArray());
        Assert.Equal(0, primitive.GetProperty("MaterialIndex").GetInt32());
        Assert.Equal(0, primitive.GetProperty("Skin").GetProperty("SkeletonIndex").GetInt32());
        Assert.Equal(0, root.GetProperty("Materials")[0].GetProperty("TextureIndex").GetInt32());
        var channel = Assert.Single(root.GetProperty("Animations")[0].GetProperty("Channels").EnumerateArray());
        Assert.Equal(0, channel.GetProperty("SkeletonIndex").GetInt32());

        foreach (var path in new[]
                 {
                     primitive.GetProperty("VertexBuffer").GetString(),
                     primitive.GetProperty("IndexBuffer").GetString(),
                     primitive.GetProperty("Skin").GetProperty("InfluenceBuffer").GetString(),
                     channel.GetProperty("TimesBuffer").GetString(),
                     channel.GetProperty("ValuesBuffer").GetString()
                 })
        {
            Assert.Contains(path!, package.Entries.Keys);
        }

        Assert.DoesNotContain(package.Entries.Keys, static name => name.Contains("mesh_0001", StringComparison.Ordinal));
        Assert.DoesNotContain(package.Entries.Keys, static name => name.Contains("anim_0001", StringComparison.Ordinal));
    }

    /// <summary>With both groups on, the package holds both parts.</summary>
    [Fact]
    public void BothPartsArePackagedWhileBothGroupsAreOn()
    {
        var root = Write(VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: true)).Manifest;

        Assert.Equal(new[] { "hidden_node", "shown_node" }, Names(root, "Nodes"));
        Assert.Equal(new[] { "hidden_rig", "shown_rig" }, Names(root, "Skeletons"));
        Assert.Equal(new[] { "hidden_clip", "shown_clip" }, Names(root, "Animations"));
    }

    /// <summary>A hidden parent of a shown node stays as a node without a mesh, so the hierarchy holds.</summary>
    [Fact]
    public void AHiddenParentOfAShownNodeStaysWithoutItsMesh()
    {
        var root = Write(VisibilityMembershipFixture.HiddenParentWithShownChild()).Manifest;

        Assert.Equal(new[] { "hidden_parent", "shown_child" }, Names(root, "Nodes"));
        Assert.Equal(new[] { "shown_mesh" }, Names(root, "Meshes"));
        var parent = root.GetProperty("Nodes")[0];
        Assert.False(parent.TryGetProperty("MeshIndex", out _));
        Assert.Equal(new[] { 1 }, parent.GetProperty("ChildNodeIndices").EnumerateArray().Select(static child => child.GetInt32()));
        Assert.Equal(0, root.GetProperty("Nodes")[1].GetProperty("MeshIndex").GetInt32());
    }

    /// <summary>
    ///     Groups without member nodes are parse options and filter nothing: the selection is the document itself,
    ///     and the package entries equal those written for the same document without any groups. Both runs use the
    ///     current writer, so this does not compare with the bytes written before membership existed; that rests on
    ///     the same instance reaching the unchanged package body.
    /// </summary>
    [Fact]
    public void GroupsWithoutMembersLeaveThePackageUnchanged()
    {
        var withGroups = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false, shownOn: false, withMembers: false);
        var withoutGroups = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false, shownOn: false, withMembers: false);
        withoutGroups.VisibilityGroups.Clear();

        Assert.Same(withGroups, BlendPackageSelection.Select(withGroups));
        var grouped = Write(withGroups);
        var plain = Write(withoutGroups);
        Assert.Equal(plain.Order, grouped.Order);
        foreach (var name in plain.Order)
        {
            Assert.Equal(plain.Entries[name], grouped.Entries[name]);
        }
    }

    /// <summary>
    ///     When the groups hide every mesh and every skeleton, the package is refused as an empty document is, as the
    ///     GLB writer refuses the same document.
    /// </summary>
    [Fact]
    public void NothingIsPackagedWhenTheGroupsHideEverything()
    {
        var document = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false, shownOn: false);

        Assert.Throws<InvalidOperationException>(() => Write(document));
    }

    /// <summary>Member groups outside PS1 are refused rather than packaged with indices left unrenumbered.</summary>
    [Fact]
    public void MemberGroupsOutsidePs1AreRefused()
    {
        var source = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false);
        var document = new ModelDocument { Name = source.Name, SourceKind = ModelSourceKind.Generic };
        document.Nodes.AddRange(source.Nodes);
        document.Meshes.AddRange(source.Meshes);
        document.VisibilityGroups.AddRange(source.VisibilityGroups);

        Assert.Throws<NotSupportedException>(() => BlendPackageSelection.Select(document));
    }

    /// <summary>Writes the package and reads back its manifest and every entry's bytes.</summary>
    private static PackageContents Write(ModelDocument document)
    {
        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "membership.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        var order = new List<string>();
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            order.Add(entry.FullName);
            entries[entry.FullName] = copy.ToArray();
        }

        using var manifest = JsonDocument.Parse(entries["manifest.json"]);
        return new PackageContents(manifest.RootElement.Clone(), order, entries);
    }

    private static string?[] Names(JsonElement root, string list) =>
        root.GetProperty(list).EnumerateArray().Select(static item => item.GetProperty("Name").GetString()).ToArray();

    /// <summary>A written package: its manifest, its entry names in archive order, and each entry's bytes.</summary>
    private sealed record PackageContents(
        JsonElement Manifest,
        IReadOnlyList<string> Order,
        IReadOnlyDictionary<string, byte[]> Entries);
}
