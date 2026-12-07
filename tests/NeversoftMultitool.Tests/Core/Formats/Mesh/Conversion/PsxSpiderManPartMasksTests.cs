// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that the parts Spider-Man (PlayStation) hides on its figures are hidden by default and switchable.</summary>
public sealed class PsxSpiderManPartMasksTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string EnterElectro = "Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)";

    /// <summary>
    ///     Each figure's default hidden parts are the ones the game hides at the start: spidey's fists, carnage's
    ///     weapon hands and rhino's second head by the leaf rule, symbi_02's part 15 and softspot's later states by the
    ///     masks; torch and venom hide nothing.
    /// </summary>
    [CorpusTheory]
    [InlineData("spidey", new[] { 6, 11 })]
    [InlineData("carnage", new[] { 14, 18 })]
    [InlineData("rhino", new[] { 16 })]
    [InlineData("symbi_02", new[] { 15 })]
    [InlineData("softspot", new[] { 2, 3 })]
    [InlineData("torch", new int[0])]
    [InlineData("venom", new int[0])]
    public void TheDefaultHidesThePartsTheGameHides(string stem, int[] hidden)
    {
        var selection = Resolve(stem, null, out _, out _);

        Assert.Equal(hidden, selection.HiddenObjectIndices.Order().ToArray());
    }

    /// <summary>The controller boxes the game hides on scorpion and both Ocks are never drawn by the spline rule.</summary>
    [CorpusTheory]
    [InlineData("scorpion", 17, 23)]
    [InlineData("docock", 18, 45)]
    [InlineData("superock", 17, 44)]
    public void TheControllerBoxesTheGameHidesAreNotDrawn(string stem, int first, int last)
    {
        var selection = Resolve(stem, null, out var file, out var source);

        Assert.Empty(selection.HiddenObjectIndices);
        var chains = PsxSplineAppendageGeometry.DiscoverControllerChains(file, source, source.ReadBytes());
        Assert.Equal(Enumerable.Range(first, last - first + 1).ToArray(),
            PsxSplineAppendageGeometry.BuildControllerObjectSet(chains).Order().ToArray());
    }

    /// <summary>softspot shows exactly one of parts 1-3 next to part 0; the start state shows part 1.</summary>
    [Theory]
    [InlineData(1, new[] { 2, 3 })]
    [InlineData(2, new[] { 1, 3 })]
    [InlineData(3, new[] { 1, 2 })]
    public void SoftspotShowsOneOfItsThreeStates(int part, int[] hidden)
    {
        var initial = Resolve("softspot", null, out _, out _);
        var states = initial.Groups
            .Where(static group => group.Source == ModelVisibilityGroupSource.EnginePartMask)
            .ToArray();
        Assert.Equal(["psx.mask.softspot.001", "psx.mask.softspot.002", "psx.mask.softspot.003"],
            states.Select(static group => group.Id).ToArray());
        Assert.Equal([true, false, false], states.Select(static group => group.IsEnabled).ToArray());
        Assert.All(states, static group =>
        {
            Assert.Equal("psx.mask.softspot", group.ExclusiveSetId);
            Assert.True(group.ExclusiveSetNeedsOne);
        });

        var overrides = states.ToDictionary(static group => group.Id, group => group.Id == $"psx.mask.softspot.{part:D3}",
            StringComparer.Ordinal);
        var chosen = Resolve("softspot", overrides, out _, out _);

        Assert.Equal(hidden, chosen.HiddenObjectIndices.Order().ToArray());
    }

    /// <summary>softspot cannot hide all three states; the start state stands in.</summary>
    [Fact]
    public void SoftspotKeepsItsStartStateWhenEveryStateIsOff()
    {
        var initial = Resolve("softspot", null, out _, out _);
        var overrides = initial.Groups.ToDictionary(static group => group.Id, static _ => false, StringComparer.Ordinal);

        var selection = Resolve("softspot", overrides, out _, out _);

        Assert.Equal([2, 3], selection.HiddenObjectIndices.Order().ToArray());
    }

    /// <summary>symbi_02 draws part 15 instead of parts 0-2 only when the user switches it on.</summary>
    [Fact]
    public void SymbioteSwapsPart15ForParts0To2()
    {
        var initial = Resolve("symbi_02", null, out _, out _);
        var swap = Assert.Single(initial.Groups, static group => group.Source == ModelVisibilityGroupSource.EnginePartMask);
        Assert.False(swap.IsEnabled);
        Assert.Null(swap.ExclusiveSetId);

        var swapped = Resolve("symbi_02", new Dictionary<string, bool>(StringComparer.Ordinal) { [swap.Id] = true },
            out _, out _);

        Assert.Equal([0, 1, 2], swapped.HiddenObjectIndices.Order().ToArray());
    }

    /// <summary>The leaf rule pairs torch's Head01 and HeadFlame, but the game draws both, so no choice is offered.</summary>
    [Fact]
    public void TorchDrawsItsHeadAndHeadFlameTogether()
    {
        var selection = Resolve("torch", null, out var file, out _);

        Assert.Contains(PsxMeshSemantics.FindAlternateLeafObjectGroups(file),
            static group => group is { DefaultObjectIndex: 19, AlternateObjectIndex: 20 });
        Assert.Empty(selection.Groups);
        Assert.Empty(selection.HiddenObjectIndices);
    }

    /// <summary>A figure's bytes under another figure's name match neither row.</summary>
    [Fact]
    public void AFileWithTheStemOfAnotherFigureGetsNoMask()
    {
        Resolve("symbi_02", null, out var symbiote, out var source);
        Resolve("softspot", null, out var softspot, out _);
        var shell = ReadShell(source);

        Assert.NotNull(PsxSpiderManPartMasks.TryMatch("SYMBI_02.PSX", symbiote, shell));
        Assert.Null(PsxSpiderManPartMasks.TryMatch("softspot.psx", symbiote, shell));
        Assert.Null(PsxSpiderManPartMasks.TryMatch("symbi_02.psx", softspot, shell));
        Assert.Null(PsxSpiderManPartMasks.TryMatch("torch.psx", softspot, shell));
    }

    /// <summary>The guard admits softspot's exact structure and nothing that differs in one count or name.</summary>
    [Fact]
    public void ASyntheticFileWithTheRightStemAndTheWrongStructureGetsNoMask()
    {
        Resolve("softspot", null, out _, out var source);
        var shell = ReadShell(source);

        Assert.NotNull(PsxSpiderManPartMasks.TryMatch("softspot.psx", Softspot(17, 12), shell));
        Assert.Null(PsxSpiderManPartMasks.TryMatch("softspot.psx", Softspot(17, 11), shell));
        Assert.Null(PsxSpiderManPartMasks.TryMatch("softspot.psx", Softspot(16, 12), shell));
        Assert.Null(PsxSpiderManPartMasks.TryMatch("softspot.psx",
            Softspot(17, 12, dummyName: "Spidey_Mysterio_Softspot_DUMMY03"), shell));
        Assert.Null(PsxSpiderManPartMasks.TryMatch("softspot.psx", Softspot(17, 12, version: 6), shell));
    }

    /// <summary>The masks were read beside a shell.bin with the tables; a file with none beside it gets no mask.</summary>
    [Fact]
    public void AFileWithoutShellTablesGetsNoMask()
    {
        Resolve("symbi_02", null, out var symbiote, out var source);

        Assert.Null(PsxSpiderManPartMasks.TryMatch("symbi_02.psx", symbiote, null));
        Assert.Null(PsxSpiderManPartMasks.TryMatch("softspot.psx", Softspot(17, 12), null));
        var selection = PsxVisibilityResolver.Resolve(source, "symbi_02.psx", symbiote, null);
        Assert.DoesNotContain(selection.Groups, static group => group.Source == ModelVisibilityGroupSource.EnginePartMask);
    }

    /// <summary>
    ///     Enter Electro ships the same symbi_02.psx, but its viewer has no row for it, so the file gets no mask and is
    ///     drawn whole.
    /// </summary>
    [Fact]
    public void EnterElectroDrawsItsSymbioteWhole()
    {
        var path = paths.FindSampleFile(EnterElectro, "symbi_02.psx");
        Assert.SkipWhen(path is null, $"The original {EnterElectro} disc files are unavailable.");
        var file = PsxMeshFile.Parse(path!);
        Assert.NotNull(file);
        var source = new FileSystemAssetSource(path!);
        var shell = ReadShell(source);
        Assert.Null(shell.FindViewerRow("symbi_02"));

        var selection = PsxVisibilityResolver.Resolve(source, "symbi_02.psx", file, null, shell);

        Assert.Null(PsxSpiderManPartMasks.TryMatch("symbi_02.psx", file, shell));
        Assert.DoesNotContain(selection.Groups, static group => group.Source == ModelVisibilityGroupSource.EnginePartMask);
        Assert.Empty(selection.HiddenObjectIndices);
    }

    private PsxVisibilitySelection Resolve(string stem, IReadOnlyDictionary<string, bool>? overrides,
        out PsxMeshFile file, out AssetSource source)
    {
        var path = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(path is null, $"The original {SpiderMan} disc files are unavailable.");
        var parsed = PsxMeshFile.Parse(path!);
        Assert.NotNull(parsed);
        file = parsed;
        source = new FileSystemAssetSource(path!);
        return PsxVisibilityResolver.Resolve(source, $"{stem}.psx", file, overrides, ReadShell(source));
    }

    /// <summary>The tables of the shell.bin beside a model of a build that has them.</summary>
    private static PsxSpiderManShell ReadShell(AssetSource source)
    {
        var shell = PsxSpiderManShell.TryRead(source, TestContext.Current.CancellationToken);
        Assert.NotNull(shell);
        return shell;
    }

    /// <summary>A four-part super shaped like softspot, with part 1's counts and part 0's name given.</summary>
    private static PsxMeshFile Softspot(int partOneVertices, int partOneFaces,
        string dummyName = "Spidey_Mysterio_Softspot_DUMMY", ushort version = 4)
    {
        (int Vertices, int Faces)[] shapes = [(4, 1), (partOneVertices, partOneFaces), (14, 11), (8, 5)];
        return new PsxMeshFile
        {
            Version = version,
            IsSuperModel = true,
            HasHierarchy = true,
            Objects = shapes.Select((_, part) => new PsxMeshObject { MeshIndex = (ushort)part, ParentIndex = part == 0 ? -1 : 0 })
                .ToList(),
            Meshes = shapes.Select(static shape => new PsxMesh
            {
                Vertices = Enumerable.Range(0, shape.Vertices).Select(static _ => new PsxVertex()).ToList(),
                Normals = [],
                Faces = Enumerable.Range(0, shape.Faces).Select(static _ => new PsxFace()).ToList()
            }).ToList(),
            MeshNameHashes = [QbKey.Hash(dummyName), 0x7603E798u, 0xB60DED69u, 0x2F04BCD3u],
            TextureHashes = []
        };
    }
}
