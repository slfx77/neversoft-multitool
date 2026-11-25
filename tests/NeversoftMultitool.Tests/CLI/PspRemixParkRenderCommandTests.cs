// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PspRemixParkRenderCommandTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    [CorpusTheory]
    [InlineData("datap.wad", "Training", true)]
    [InlineData("datap", "TR", false)]
    public async Task NamedSelectionComposesTheSkyAndRespectsTheObjectSwitch(string relative, string selector, bool includeObjects)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The retail Remix source is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game), "PSP_GAME", "USRDIR", relative);
        Assert.SkipUnless(Directory.Exists(path) || File.Exists(path), "The retail Remix input is unavailable.");
        using var log = new StringWriter(CultureInfo.InvariantCulture);
        var rendered = false;
        var command = MeshRenderCommand.Create(async (options, _, token) =>
        {
            var selected = NamedParkRenderInput.Open(path, options.LevelName, token);
            await using var owner = selected.Inputs;
            var park = selected.Remix;
            Assert.NotNull(park);
            var source = selected.Scene;
            Assert.Equal(includeObjects, options.IncludeLevelObjects);
            if (File.Exists(path))
            {
                var archived = Assert.IsType<ArchiveAssetSource>(source);
                Assert.Same(park.MainOccurrences[0], archived.Entry);
                Assert.Same(archived, selected.Archive!.Source);
                Assert.Equal("levels/tr/tr.psp_level", selected.Archive.GetReference(archived).Path, ignoreCase: true);
            }
            else
            {
                Assert.Null(selected.Archive);
                Assert.IsType<FileSystemAssetSource>(source);
            }
            var sourceModel = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = source,
                SourceKind = ModelSourceKind.XbxScene,
                FileName = source.EntryName,
                OutputStem = "tr",
                IncludeLevelObjects = options.IncludeLevelObjects,
                CancellationToken = token
            });
            Assert.True(PspRemixParkSceneAdapter.TryAdapt(sourceModel, source.DisplayName, park, out var scene,
                out var reason, token), reason);
            Assert.NotNull(scene);
            Assert.Contains(scene.Nodes, n => n.Presentation?.IsSky == true);
            Assert.Equal(includeObjects, scene.Nodes.Any(n => n.Name.EndsWith("LO_YardGates02", StringComparison.Ordinal)));
            Assert.Equal(includeObjects, scene.Nodes.Any(n => n.Name.EndsWith("LO_forlease03", StringComparison.Ordinal)));
            Assert.Contains(scene.Images, image => image.MipLevels.Count > 0);
            Assert.False(PspRemixParkSceneAdapter.TryAdapt(sourceModel, source.DisplayName, park with { Sky = null },
                out var rejected, out var rejectionReason, token));
            Assert.Null(rejected);
            Assert.Contains("layers", rejectionReason, StringComparison.Ordinal);
            rendered = true;
        }, log);
        string[] args = includeObjects ? [path, "--level", selector] : [path, "--level", selector, "--no-level-objects"];
        var parse = command.Parse(args);
        Assert.Empty(parse.Errors);
        var code = await parse.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);
        Assert.True(code == 0, log.ToString());
        Assert.True(rendered);
    }

    [CorpusFact]
    public void NamingAParkCannotReplaceAnExplicitSkySelection()
    {
        var sky = paths.FindSampleFile(Game, "tr_sky.psp_level");
        Assert.SkipWhen(sky is null, "The retail Training sky is unavailable.");
        Assert.Throws<InvalidDataException>(() =>
            NamedParkRenderInput.Open(sky, "TRAINING", TestContext.Current.CancellationToken));
    }
}
