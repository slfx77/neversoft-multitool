// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the group states and the node rule the writers filter by.</summary>
public sealed class ModelVisibilityMembershipTests
{
    /// <summary>
    ///     Without overrides each group keeps its own state. With overrides an override wins and a group they do not
    ///     name takes its authored default, as the import reads its overrides.
    /// </summary>
    [Fact]
    public void ResolveStates_OwnStatesWithoutOverridesElseOverrideOrDefault()
    {
        var document = Document(
            VisibilityMembershipFixture.Group("a", true, [0]),
            VisibilityMembershipFixture.Group("b", false, [1]));

        var own = ModelVisibilityMembership.ResolveStates(document, null);
        var overridden = ModelVisibilityMembership.ResolveStates(
            document, new Dictionary<string, bool> { ["a"] = false });

        Assert.True(own["a"]);
        Assert.False(own["b"]);
        Assert.False(overridden["a"]);
        Assert.True(overridden["b"]);
    }

    /// <summary>A group is on only while every group it sits inside is on, however deep.</summary>
    [Fact]
    public void ResolveStates_AndsEachGroupWithItsParents()
    {
        var document = Document(
            VisibilityMembershipFixture.Group("grandchild", true, [2], "child"),
            VisibilityMembershipFixture.Group("child", true, [1], "outer"),
            VisibilityMembershipFixture.Group("outer", true, [0]));

        var allOn = ModelVisibilityMembership.ResolveStates(document, null);
        var outerOff = ModelVisibilityMembership.ResolveStates(
            document, new Dictionary<string, bool> { ["outer"] = false });

        Assert.DoesNotContain(false, allOn.Values);
        Assert.False(outerOff["outer"]);
        Assert.False(outerOff["child"]);
        Assert.False(outerOff["grandchild"]);
    }

    /// <summary>A parent or cell group the document does not hold, and a loop through either, are refused.</summary>
    [Fact]
    public void ResolveStates_RefusesUnknownParentsAndLoops()
    {
        var unknown = Document(VisibilityMembershipFixture.Group("a", true, [0], "missing"));
        var loop = Document(
            VisibilityMembershipFixture.Group("a", true, [0], "b"),
            VisibilityMembershipFixture.Group("b", true, [1], "a"));
        var unknownCellGroup = Document(
            VisibilityMembershipFixture.Group("a", true, [0]) with { CellGroupIds = ["missing"] });
        var cellLoop = Document(
            VisibilityMembershipFixture.Group("a", true, [0]) with { CellGroupIds = ["b"] },
            VisibilityMembershipFixture.Group("b", true, [1], "a"));

        Assert.Throws<InvalidDataException>(() => ModelVisibilityMembership.ResolveStates(unknown, null));
        Assert.Throws<InvalidDataException>(() => ModelVisibilityMembership.ResolveStates(loop, null));
        Assert.Throws<InvalidDataException>(() => ModelVisibilityMembership.ResolveStates(unknownCellGroup, null));
        Assert.Throws<InvalidDataException>(() => ModelVisibilityMembership.ResolveStates(cellLoop, null));
    }

    /// <summary>
    ///     A cell, the nodes two trigger groups share, is on only while both groups are on: the node states equal
    ///     the objects the parse leaves visible, where an object is hidden when any group that holds it is off.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ShownNodes_ACellIsShownOnlyWhileAllItsGroupsAreOnAsTheParseDecides(bool aOn, bool bOn)
    {
        PsxVisibilityGroupDefinition[] definitions = [Trigger("a", [0, 2]), Trigger("b", [1, 2])];
        var overrides = new Dictionary<string, bool> { ["a"] = aOn, ["b"] = bOn };
        var hidden = PsxVisibilityResolver.Select(definitions, overrides).HiddenObjectIndices;
        var document = Document(
            VisibilityMembershipFixture.Group("a", true, [0]),
            VisibilityMembershipFixture.Group("b", true, [1]),
            VisibilityMembershipFixture.Group("a+b", true, [2]) with { CellGroupIds = ["a", "b"] });

        var states = ModelVisibilityMembership.ResolveStates(document, overrides);
        var shown = ModelVisibilityMembership.ShownNodes(document, states);

        Assert.Equal(aOn && bOn, states["a+b"]);
        for (var node = 0; node < shown.Length; node++)
        {
            Assert.Equal(!hidden.Contains(node), shown[node]);
        }
    }

    /// <summary>
    ///     With every group named by the overrides, exclusive sets come out exactly as the parse decides them,
    ///     including two choices of one set turned on and a set that needs one left empty.
    /// </summary>
    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, true)]
    public void ResolveStates_ExclusiveSetsMatchTheParse(bool first, bool second, bool third, bool lamp)
    {
        PsxVisibilityGroupDefinition[] definitions =
        [
            Definition("first", false, "menu", needsOne: true),
            Definition("second", true, "menu", needsOne: true),
            Definition("third", false, "alt", needsOne: false),
            Definition("lamp", true, null, needsOne: false)
        ];
        var overrides = new Dictionary<string, bool>
        {
            ["first"] = first, ["second"] = second, ["third"] = third, ["lamp"] = lamp
        };

        var parsed = PsxVisibilityResolver.Select(definitions, overrides).Groups;
        var document = new ModelDocument { Name = "parity" };
        document.VisibilityGroups.AddRange(PsxVisibilityResolver.Select(definitions, null).Groups);
        var resolved = ModelVisibilityMembership.ResolveStates(document, overrides);

        Assert.All(parsed, group => Assert.Equal(group.IsEnabled, resolved[group.Id]));
    }

    /// <summary>
    ///     Overrides that name only some groups give what the parse with the same overrides gives, whatever states
    ///     the document was parsed with: here the set's default choice returns once the other choice is turned off.
    /// </summary>
    [Fact]
    public void ResolveStates_PartialOverridesMatchTheParse()
    {
        PsxVisibilityGroupDefinition[] definitions =
        [
            Definition("lit", true, "lights", needsOne: false),
            Definition("dark", false, "lights", needsOne: false),
            Definition("lamp", true, null, needsOne: false)
        ];
        var document = new ModelDocument { Name = "parity" };
        document.VisibilityGroups.AddRange(PsxVisibilityResolver.Select(
            definitions, new Dictionary<string, bool> { ["dark"] = true, ["lamp"] = false }).Groups);
        var overrides = new Dictionary<string, bool> { ["dark"] = false };

        var parsed = PsxVisibilityResolver.Select(definitions, overrides).Groups;
        var resolved = ModelVisibilityMembership.ResolveStates(document, overrides);

        Assert.True(resolved["lit"]);
        Assert.All(parsed, group => Assert.Equal(group.IsEnabled, resolved[group.Id]));
    }

    /// <summary>A node listed by several groups is shown when any of them is on, and hidden when all are off.</summary>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void ShownNodes_ANodeInSeveralGroupsIsShownWhenAnyIsOn(bool firstOn, bool secondOn, bool expected)
    {
        var document = Document(
            VisibilityMembershipFixture.Group("first", firstOn, [0]),
            VisibilityMembershipFixture.Group("second", secondOn, [0, 1]));

        var shown = ModelVisibilityMembership.ShownNodes(
            document, ModelVisibilityMembership.ResolveStates(document, null));

        Assert.Equal(expected, shown[0]);
        Assert.Equal(secondOn, shown[1]);
    }

    /// <summary>
    ///     An unlisted node follows its parent, while a listed node keeps its own group's state under a hidden
    ///     parent.
    /// </summary>
    [Fact]
    public void ShownNodes_UnlistedChildFollowsItsParentAndListedChildKeepsItsOwnState()
    {
        var document = Document(
            VisibilityMembershipFixture.Group("parent", false, [0]),
            VisibilityMembershipFixture.Group("listed", true, [2]));
        document.Nodes[0].ChildNodeIndices.AddRange([1, 2]);

        var shown = ModelVisibilityMembership.ShownNodes(
            document, ModelVisibilityMembership.ResolveStates(document, null));

        Assert.False(shown[0]);
        Assert.False(shown[1]);
        Assert.True(shown[2]);
    }

    /// <summary>Groups without member nodes are parse options: every node is shown and the stored count stands.</summary>
    [Fact]
    public void ADocumentWithoutMemberGroupsShowsEverything()
    {
        var document = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn: false, shownOn: false, withMembers: false);
        document.TriangleCount = 7;
        var states = ModelVisibilityMembership.ResolveStates(document, null);

        Assert.False(ModelVisibilityMembership.HasMemberGroups(document));
        Assert.DoesNotContain(false, ModelVisibilityMembership.ShownNodes(document, states));
        Assert.Equal(7, ModelVisibilityMembership.CountShownTriangles(document, states));
    }

    /// <summary>Each shown node counts the triangles of the mesh it draws; hidden nodes count nothing.</summary>
    [Theory]
    [InlineData(true, true, 2)]
    [InlineData(false, true, 1)]
    [InlineData(false, false, 0)]
    public void CountShownTriangles_CountsTheMeshesOfShownNodes(bool hiddenOn, bool shownOn, int expected)
    {
        var document = VisibilityMembershipFixture.TwoSkinnedParts(hiddenOn, shownOn);

        var count = ModelVisibilityMembership.CountShownTriangles(
            document, ModelVisibilityMembership.ResolveStates(document, null));

        Assert.Equal(expected, count);
    }

    private static ModelDocument Document(params ModelVisibilityGroup[] groups)
    {
        var document = new ModelDocument { Name = "membership" };
        for (var node = 0; node < 3; node++)
        {
            document.Nodes.Add(new ModelNode { Name = $"node_{node}" });
        }

        document.VisibilityGroups.AddRange(groups);
        return document;
    }

    private static PsxVisibilityGroupDefinition Definition(string id, bool isDefault, string? set, bool needsOne) =>
        new(id, id, isDefault, ModelVisibilityGroupSource.MenuModelChoice, "fixture", set,
            new HashSet<int>(), new HashSet<int>())
        {
            ExclusiveSetNeedsOne = needsOne
        };

    /// <summary>A trigger range, on by default, that has geometry only for its on state.</summary>
    private static PsxVisibilityGroupDefinition Trigger(string id, int[] objects) =>
        new(id, id, true, ModelVisibilityGroupSource.TriggerCondition, "fixture", null,
            new HashSet<int>(objects), new HashSet<int>());
}
