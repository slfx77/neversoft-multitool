// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that a file the Spider-Man main menu shows one model at a time offers its models one at a time.</summary>
public sealed class PsxMenuModelChoicesTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>icons.psx offers memory, records, special and gallery in menu table order; only memory is drawn.</summary>
    [Fact]
    public void IconsOffersTheFourMenuModelsInMenuOrder()
    {
        var selection = Resolve("icons", null);

        var choices = selection.Groups
            .Where(static group => group.Source == ModelVisibilityGroupSource.MenuModelChoice)
            .ToArray();
        Assert.Equal(["memory", "records", "special", "gallery"], choices.Select(static group => group.Label).ToArray());
        // Each menu model is a mesh index; icons.psx places mesh i with object i.
        Assert.Equal(["psx.menu.icons.0", "psx.menu.icons.2", "psx.menu.icons.3", "psx.menu.icons.1"],
            choices.Select(static group => group.Id).ToArray());
        Assert.Equal([true, false, false, false], choices.Select(static group => group.DefaultEnabled).ToArray());
        Assert.Equal([true, false, false, false], choices.Select(static group => group.IsEnabled).ToArray());
        Assert.All(choices, static group =>
        {
            Assert.Equal("psx.menu.icons", group.ExclusiveSetId);
            Assert.True(group.ExclusiveSetNeedsOne);
            Assert.StartsWith("shell.bin menu record ", group.SourceReference, StringComparison.Ordinal);
        });
        Assert.Equal([1, 2, 3], selection.HiddenObjectIndices.Order().ToArray());
    }

    /// <summary>Choosing gallery (model 1) draws object 1 alone, whether or not the other choices are named.</summary>
    [Fact]
    public void ChoosingGalleryShowsOnlyModelOne()
    {
        var alone = Resolve("icons", new Dictionary<string, bool>(StringComparer.Ordinal) { ["psx.menu.icons.1"] = true });
        Assert.Equal("gallery", Assert.Single(alone.Groups, static group => group.IsEnabled).Label);
        Assert.Equal([0, 2, 3], alone.HiddenObjectIndices.Order().ToArray());

        var everyChoice = Resolve("icons", new Dictionary<string, bool>(StringComparer.Ordinal)
        {
            ["psx.menu.icons.0"] = false,
            ["psx.menu.icons.2"] = false,
            ["psx.menu.icons.3"] = false,
            ["psx.menu.icons.1"] = true
        });
        Assert.Equal([0, 2, 3], everyChoice.HiddenObjectIndices.Order().ToArray());
    }

    /// <summary>The parsed picture holds memory's object only, so the tile and PNG routes draw one icon.</summary>
    [Fact]
    public void TheParsedIconsDrawOnlyMemory()
    {
        var path = paths.FindSampleFile(SpiderMan, "icons.psx");
        Assert.SkipWhen(path is null, $"The original {SpiderMan} disc files are unavailable.");
        var source = new FileSystemAssetSource(path!);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "icons", SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });

        Assert.NotEmpty(document.Nodes);
        Assert.All(document.Nodes, static node => Assert.StartsWith("object_000", node.Name, StringComparison.Ordinal));
        Assert.Equal(4, document.VisibilityGroups.Count(static group => group.Source == ModelVisibilityGroupSource.MenuModelChoice));
    }

    [CorpusFact]
    public void APreviewCanSwitchIconsUsingTheSameGeometryAndExportOnlyTheChosenIcon()
    {
        var path = paths.FindSampleFile(SpiderMan, "icons.psx");
        Assert.SkipWhen(path is null, $"The original {SpiderMan} disc files are unavailable.");
        var source = new FileSystemAssetSource(path!);
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "icons", SourceKind = ModelSourceKind.Psx,
            RetainPsxMenuModels = true, CancellationToken = token
        });

        var members = document.VisibilityGroups.SelectMany(static group =>
            Assert.IsAssignableFrom<IReadOnlyList<int>>(group.MemberNodeIndices)).ToArray();
        Assert.Equal(Enumerable.Range(0, document.Nodes.Count), members.Order());
        Assert.Equal(4, PsxSceneLayerSets.Create(document, token).Count);
        Assert.False(PsxSceneLayerSets.HasParseOptionGroups(document));
        var initial = ModelVisibilityMembership.ResolveStates(document, null);
        var gallery = ModelVisibilityMembership.ResolveStates(document,
            ModelVisibilityChoice.Apply(document.VisibilityGroups, "psx.menu.icons.1", true));
        Assert.All(VisibleNames(initial), static name => Assert.StartsWith("object_000", name, StringComparison.Ordinal));
        Assert.All(VisibleNames(gallery), static name => Assert.StartsWith("object_001", name, StringComparison.Ordinal));

        var exported = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "icons", SourceKind = ModelSourceKind.Psx,
            VisibilityOverrides = gallery, CancellationToken = token
        });
        Assert.Equal(ModelVisibilityMembership.CountShownTriangles(document, gallery), exported.TriangleCount);
        Assert.All(exported.Nodes, static node => Assert.StartsWith("object_001", node.Name, StringComparison.Ordinal));
        var (glb, triangles) = ModelExportService.BuildGlbBytes(exported);
        Assert.NotNull(glb);
        Assert.Equal(exported.TriangleCount, triangles);

        IEnumerable<string> VisibleNames(IReadOnlyDictionary<string, bool> states)
        {
            var shown = ModelVisibilityMembership.ShownNodes(document, states);
            var names = document.Nodes.Where((_, index) => shown[index]).Select(static node => node.Name).ToArray();
            Assert.NotEmpty(names);
            return names;
        }
    }

    /// <summary>Turning every choice off is not a state: the default choice stays on.</summary>
    [Fact]
    public void TurningEveryChoiceOffKeepsTheDefault()
    {
        PsxVisibilityGroupDefinition[] definitions = [Choice("memory", 0, true), Choice("records", 1, false), Choice("gallery", 2, false)];
        var overrides = definitions.ToDictionary(static definition => definition.Id, static _ => false, StringComparer.Ordinal);

        var selection = PsxVisibilityResolver.Select(definitions, overrides);

        Assert.Equal("memory", Assert.Single(selection.Groups, static group => group.IsEnabled).Label);
        Assert.Equal([1, 2], selection.HiddenObjectIndices.Order().ToArray());
    }

    /// <summary>A set that needs one choice and names no default turns its first choice on.</summary>
    [Fact]
    public void ANeedsOneSetWithoutADefaultTurnsOnItsFirstChoice()
    {
        PsxVisibilityGroupDefinition[] definitions = [Choice("records", 1, false), Choice("gallery", 2, false)];

        var selection = PsxVisibilityResolver.Select(definitions, null);

        Assert.Equal("records", Assert.Single(selection.Groups, static group => group.IsEnabled).Label);
        Assert.Equal([2], selection.HiddenObjectIndices.Order().ToArray());
    }

    /// <summary>
    ///     items.psx is named by three records but only model 5 of its nine objects, and control.psx is a super:
    ///     neither gets a choice, and every object stays drawn.
    /// </summary>
    [Theory]
    [InlineData("items")]
    [InlineData("control")]
    public void AFileWithoutMenuRecordsForEveryObjectGetsNoChoice(string stem)
    {
        var selection = Resolve(stem, null);

        Assert.DoesNotContain(selection.Groups, static group => group.Source == ModelVisibilityGroupSource.MenuModelChoice);
        Assert.Empty(selection.HiddenObjectIndices);
    }

    private PsxVisibilitySelection Resolve(string stem, IReadOnlyDictionary<string, bool>? overrides)
    {
        var path = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(path is null, $"The original {SpiderMan} disc files are unavailable.");
        var file = PsxMeshFile.Parse(path!);
        Assert.NotNull(file);
        var source = new FileSystemAssetSource(path!);
        var shell = PsxSpiderManShell.TryRead(source, TestContext.Current.CancellationToken);
        Assert.NotNull(shell);
        return PsxVisibilityResolver.Resolve(source, $"{stem}.psx", file, overrides, shell);
    }

    private static PsxVisibilityGroupDefinition Choice(string label, int objectIndex, bool isDefault) =>
        new($"psx.menu.fixture.{objectIndex}", label, isDefault, ModelVisibilityGroupSource.MenuModelChoice, "fixture",
            "psx.menu.fixture", new HashSet<int> { objectIndex }, new HashSet<int>())
        {
            ExclusiveSetNeedsOne = true
        };
}
