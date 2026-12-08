// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>A PS1 group that lists its nodes becomes a layer set of the native scene; a parse option does not.</summary>
public sealed class PsxSceneLayerSetsTests(TestPaths paths)
{
    [Fact]
    public void Create_TurnsOnlyMemberGroupsIntoSets()
    {
        var document = new ModelDocument { Name = "groups", SourceKind = ModelSourceKind.Psx };
        document.VisibilityGroups.Add(Group("option", null));
        document.VisibilityGroups.Add(Group("room", [2, 5], exclusive: "rooms", defaultEnabled: false));

        var set = Assert.Single(PsxSceneLayerSets.Create(document, TestContext.Current.CancellationToken));

        Assert.Equal("room", set.Id);
        Assert.Equal([2, 5], set.Members);
        Assert.False(set.DefaultOn);
        Assert.Equal("rooms", set.ExclusiveGroup);
        Assert.Equal("neversoft.psx.TriggerRange", set.SourceKind);
        Assert.True(PsxSceneLayerSets.IsPsxSet(set));
    }

    [Fact]
    public void ParseOptions_AreGroupsWithoutMembersThatNoCellOrChildNames()
    {
        var document = new ModelDocument { Name = "cells", SourceKind = ModelSourceKind.Psx };
        document.VisibilityGroups.Add(Group("a", null));
        document.VisibilityGroups.Add(Group("b", null));
        document.VisibilityGroups.Add(Group("a+b", [0]) with { CellGroupIds = ["a", "b"] });
        Assert.False(PsxSceneLayerSets.HasParseOptionGroups(document));

        document.VisibilityGroups.Add(Group("ghosts", null));
        Assert.True(PsxSceneLayerSets.HasParseOptionGroups(document));
    }

    [CorpusFact]
    public void PacketScene_KeepsAMemberGroupAsALayerSet()
    {
        var path = paths.FindSampleFile("Spider-Man (2000-9-1, PSX - Final)", "goldfish.psx");
        Assert.SkipWhen(path == null, "goldfish.psx is not available");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = "goldfish.psx",
            OutputStem = "goldfish",
            SourceKind = ModelSourceKind.Psx
        });
        document.VisibilityGroups.Add(Group("first", [0]));
        var revision = ((PsxNativeSource)document.NativeSource!).File.Version;
        var token = TestContext.Current.CancellationToken;

        var admitted = revision == 3
            ? PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, path, out var scene, out var reason, token)
            : PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, path, out scene, out reason, token);

        Assert.True(admitted, reason);
        var set = Assert.Single(scene!.LayerSets);
        Assert.Equal([0], set.Members);
    }

    private static ModelVisibilityGroup Group(string id, IReadOnlyList<int>? members, string? exclusive = null,
        bool defaultEnabled = true) => new()
    {
        Id = id,
        Label = id,
        DefaultEnabled = defaultEnabled,
        IsEnabled = defaultEnabled,
        Source = ModelVisibilityGroupSource.TriggerRange,
        SourceReference = id,
        ExclusiveSetId = exclusive,
        MemberNodeIndices = members
    };
}
