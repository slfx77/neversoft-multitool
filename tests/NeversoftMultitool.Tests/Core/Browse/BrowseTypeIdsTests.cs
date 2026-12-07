// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>The Files type filter rows: what each node counts under, and labels that never repeat (B7).</summary>
public sealed class BrowseTypeIdsTests
{
    [Fact]
    public void PsxCountsUnderModelAndTexture()
    {
        Assert.Equal([BrowseTypeIds.Model, BrowseTypeIds.Texture],
            BrowseTypeIds.Of(BrowseNodeKind.File, BrowseMedia.Model | BrowseMedia.Texture));
    }

    /// <summary>A folder is one Folders row, whatever its name looks like.</summary>
    [Fact]
    public void FolderCountsOnce()
    {
        Assert.Equal([BrowseTypeIds.Folder], BrowseTypeIds.Of(BrowseNodeKind.Folder, BrowseMedia.None));
        Assert.Equal([BrowseTypeIds.Folder], BrowseTypeIds.Of(BrowseNodeKind.Folder, BrowseMedia.Texture));
    }

    /// <summary>B1: an archive-named texture (x.img.ps2) counts under Textures only, never under Archives.</summary>
    [Fact]
    public void ArchiveNamedTextureCountsUnderMediaOnly()
    {
        var classification = BrowseClassifierTests.WithTextureRule.Classify("skater.img.ps2");
        Assert.Equal([BrowseTypeIds.Texture], BrowseTypeIds.Of(classification.Kind, classification.Media));
    }

    [Fact]
    public void UnopenedArchiveCountsUnderArchives()
    {
        Assert.Equal([BrowseTypeIds.Archive], BrowseTypeIds.Of(BrowseNodeKind.Archive, BrowseMedia.None));
    }

    /// <summary>A container counts under Containers and under each media it holds.</summary>
    [Fact]
    public void ContainerCountsUnderContainersAndItsMedia()
    {
        Assert.Equal([BrowseTypeIds.Container, BrowseTypeIds.Texture],
            BrowseTypeIds.Of(BrowseNodeKind.Container, BrowseMedia.Texture));
    }

    [Fact]
    public void UnclaimedFileCountsAsOther()
    {
        Assert.Equal([BrowseTypeIds.Other], BrowseTypeIds.Of(BrowseNodeKind.File, BrowseMedia.None));
    }

    /// <summary>Every row's label key exists in the catalog Files resolves through.</summary>
    [Fact]
    public void LabelsResolveInTheCatalog()
    {
        var catalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        foreach (var (_, labelKey) in BrowseTypeIds.All)
        {
            Assert.NotEqual(labelKey, catalog.GetString(labelKey));
        }

        Assert.Equal("Containers", catalog.GetString("Browser.AssetType.Container"));
    }

    /// <summary>B7: no two rows share a label key or a label text, so the filter never shows a duplicate row.</summary>
    [Fact]
    public void NoTwoRowsShareALabel()
    {
        var catalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        var rows = BrowseTypeIds.All;
        Assert.Equal(rows.Count, rows.Select(static row => row.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(rows.Count, rows.Select(static row => row.LabelKey).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(rows.Count,
            rows.Select(row => catalog.GetString(row.LabelKey)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Count());
    }

    /// <summary>The census counts each node under every row it belongs to, in row order, and leaves out empty rows.</summary>
    [Fact]
    public void CensusCountsInRowOrder()
    {
        var root = new BrowseNode("Root", string.Empty, BrowseClassification.Folder, null, null,
            new SourceRootOrigin("test:"));
        BrowseNode[] nodes =
        [
            Node(root, "readme.txt", BrowseNodeKind.File, BrowseMedia.None),
            Node(root, "bits.psx", BrowseNodeKind.File, BrowseMedia.Model | BrowseMedia.Texture),
            Node(root, "CD.WAD", BrowseNodeKind.Archive, BrowseMedia.None),
            Node(root, "Psx", BrowseNodeKind.Folder, BrowseMedia.None),
            Node(root, "song.wav", BrowseNodeKind.File, BrowseMedia.Audio)
        ];
        var census = BrowseTypeIds.Census(nodes, TestContext.Current.CancellationToken);
        Assert.Equal(
            [("folder", 1L), ("archive", 1L), ("model", 1L), ("texture", 1L), ("audio", 1L), ("other", 1L)],
            census.Select(static option => (option.Id, option.Count)));
        Assert.Equal("Browser.AssetType.Folder", census[0].LabelKey);
    }

    /// <summary>A hand-made node below a root.</summary>
    /// <param name="root">The parent.</param>
    /// <param name="name">The name.</param>
    /// <param name="kind">The kind.</param>
    /// <param name="media">The media.</param>
    /// <returns>The node.</returns>
    private static BrowseNode Node(BrowseNode root, string name, BrowseNodeKind kind, BrowseMedia media) =>
        new(name, name, new BrowseClassification(kind, media, kind == BrowseNodeKind.Archive), 1, root,
            new SourceEntryOrigin(new AssetReference("test:", name), null));
}
