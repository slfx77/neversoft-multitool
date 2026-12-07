// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the rule a visibility list follows when the user switches one group.</summary>
public sealed class ModelVisibilityChoiceTests
{
    /// <summary>Checking a choice clears the other choices of its set and leaves other groups alone.</summary>
    [Fact]
    public void CheckingAChoiceClearsItsSiblings()
    {
        var states = ModelVisibilityChoice.Apply(MenuWithLamp(), "gallery", true);

        Assert.False(states["memory"]);
        Assert.False(states["records"]);
        Assert.True(states["gallery"]);
        Assert.True(states["lamp"]);
    }

    /// <summary>Unchecking the only checked choice of a set that needs one is refused.</summary>
    [Fact]
    public void TheLastChoiceOfANeedsOneSetCannotBeCleared()
    {
        var states = ModelVisibilityChoice.Apply(MenuWithLamp(), "memory", false);

        Assert.True(states["memory"]);
        Assert.False(states["records"]);
        Assert.False(states["gallery"]);
    }

    /// <summary>The states the list holds win over the states the groups were built with.</summary>
    [Fact]
    public void TheListsStatesDecideWhichChoiceIsTheLast()
    {
        var current = new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["memory"] = false,
            ["records"] = false,
            ["gallery"] = true,
            ["lamp"] = true
        };

        var keeps = ModelVisibilityChoice.Apply(MenuWithLamp(), "gallery", false, current);
        Assert.True(keeps["gallery"]);
        Assert.False(keeps["memory"]);

        var clears = ModelVisibilityChoice.Apply(MenuWithLamp(), "memory", false, current);
        Assert.False(clears["memory"]);
        Assert.True(clears["gallery"]);
    }

    /// <summary>An ordinary exclusive set, such as alternate heads, can have every choice off.</summary>
    [Fact]
    public void AnOrdinaryExclusiveSetCanBeAllOff()
    {
        ModelVisibilityGroup[] heads =
        [
            Group("skin", "heads", true, false),
            Group("bald", "heads", false, false)
        ];

        var states = ModelVisibilityChoice.Apply(heads, "skin", false);

        Assert.False(states["skin"]);
        Assert.False(states["bald"]);
    }

    private static ModelVisibilityGroup[] MenuWithLamp() =>
    [
        Group("memory", "menu", true, true),
        Group("records", "menu", false, true),
        Group("gallery", "menu", false, true),
        Group("lamp", null, true, false)
    ];

    private static ModelVisibilityGroup Group(string id, string? exclusiveSetId, bool isEnabled, bool needsOne) => new()
    {
        Id = id,
        Label = id,
        DefaultEnabled = isEnabled,
        IsEnabled = isEnabled,
        Source = needsOne ? ModelVisibilityGroupSource.MenuModelChoice : ModelVisibilityGroupSource.AlternateGeometry,
        SourceReference = "fixture",
        ExclusiveSetId = exclusiveSetId,
        ExclusiveSetNeedsOne = needsOne
    };
}
