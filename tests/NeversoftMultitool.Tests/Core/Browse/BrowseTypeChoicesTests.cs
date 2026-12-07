// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>The type filter keeps the person's choices while levels with other types are shown.</summary>
public sealed class BrowseTypeChoicesTests
{
    private static readonly BrowserTypeFilterOption[] Root =
    [
        new(BrowseTypeIds.Folder, "Files.TypeFilter.Folders", 2),
        new(BrowseTypeIds.Archive, "Files.TypeFilter.Archives", 2),
        new(BrowseTypeIds.Model, "Files.TypeFilter.Models", 1)
    ];

    private static readonly BrowserTypeFilterOption[] Child = [new(BrowseTypeIds.Model, "Files.TypeFilter.Models", 3)];

    /// <summary>The review's case: uncheck Archives at the root, enter a level without archives, press Up.</summary>
    [Fact]
    public void TypeTurnedOffStaysOffAfterALevelWithoutIt()
    {
        var choices = new BrowseTypeChoices();
        choices.ReplaceOptions(Root);
        choices.Selection.SetSelected(BrowseTypeIds.Archive, false);

        choices.ReplaceOptions(Child);
        choices.ReplaceOptions(Root);

        Assert.False(choices.IsSelected(BrowseTypeIds.Archive));
        Assert.True(choices.IsSelected(BrowseTypeIds.Folder));
        Assert.True(choices.IsSelected(BrowseTypeIds.Model));
    }

    /// <summary>A type turned on again is forgotten as a choice, so it stays on after a level without it.</summary>
    [Fact]
    public void TypeTurnedOnAgainIsShownLater()
    {
        var choices = new BrowseTypeChoices();
        choices.ReplaceOptions(Root);
        choices.Selection.SetSelected(BrowseTypeIds.Archive, false);
        choices.Selection.SetSelected(BrowseTypeIds.Archive, true);

        choices.ReplaceOptions(Child);
        choices.ReplaceOptions(Root);

        Assert.True(choices.IsSelected(BrowseTypeIds.Archive));
        Assert.Empty(choices.Hidden);
    }

    /// <summary>Clearing all from the control is the person's choice for every shown type.</summary>
    [Fact]
    public void SelectNoneHidesEveryShownType()
    {
        var choices = new BrowseTypeChoices();
        choices.ReplaceOptions(Root);
        choices.Selection.SelectAll(false);

        choices.ReplaceOptions(Child);

        Assert.False(choices.IsSelected(BrowseTypeIds.Model));
        Assert.Equal(3, choices.Hidden.Count);
    }

    /// <summary>A new source starts with every type shown.</summary>
    [Fact]
    public void ClearForgetsTheChoices()
    {
        var choices = new BrowseTypeChoices();
        choices.ReplaceOptions(Root);
        choices.Selection.SetSelected(BrowseTypeIds.Archive, false);

        choices.Clear();
        choices.ReplaceOptions(Root);

        Assert.Empty(choices.Hidden);
        Assert.True(choices.IsSelected(BrowseTypeIds.Archive));
    }
}
