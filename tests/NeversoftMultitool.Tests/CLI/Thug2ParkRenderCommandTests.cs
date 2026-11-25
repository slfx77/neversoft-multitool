// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thug2ParkRenderCommandTests(TestPaths paths)
{
    private const string Xbox = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";
    private const string Windows = "Tony Hawk's Underground 2 (2004-10-5, PC - Final)";
    private const string Game = "Installed/Tony Hawk's Underground 2/Game";

    [CorpusTheory]
    [InlineData(Xbox, "data/pre/DJscn.prx", null, "DJ", true)]
    [InlineData(Xbox, "data/pre/qb_scripts.prx", "Downhill Jam", "DJ", true)]
    [InlineData(Xbox, "data/pre/qb_scripts", "DJ", "DJ", false)]
    [InlineData(Windows, Game, "Downhill Jam", "DJ", false)]
    [InlineData(Windows, Game + "/Data", "DJ_net", "DJ_net", false)]
    public async Task NamedCaptureSelectsAndRetainsTheMenuGeometry(string release, string relative, string? selector,
        string stem, bool packed)
    {
        ArgumentNullException.ThrowIfNull(relative);
        var path = GetInput(release, relative);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var captured = false;
        var command = MeshRenderCommand.Create(async (options, _, token) =>
        {
            var selected = Thug2ParkRenderInput.Open(Path.GetFullPath(options.Input), options.LevelName, token);
            await using var owner = selected.Inputs;
            Assert.Equal(stem + ".scn.xbx", selected.Scene.EntryName, ignoreCase: true);
            Assert.Equal(stem, options.GetOutputStem(selected.Scene.EntryName), ignoreCase: true);
            if (packed)
            {
                var source = Assert.IsType<ArchiveAssetSource>(selected.Scene);
                Assert.NotNull(selected.Archive);
                Assert.Same(source, selected.Archive.Source);
                Assert.Equal("levels/DJ/DJ.scn.xbx", selected.Archive.GetReference(source).Path, ignoreCase: true);
                Assert.True(Thug2XbxPackedParkCatalog.TryResolve(source, out var park, token));
                Assert.NotNull(park);
                Assert.Same(source.Backend, park.SkySource.Backend);
                Assert.Equal("DJscn.prx", Path.GetFileName(source.Backend.ArchivePath), ignoreCase: true);
            }
            else
            {
                Assert.Null(selected.Archive);
                Assert.IsType<FileSystemAssetSource>(selected.Scene);
            }
            captured = true;
        }, output);
        var args = selector == null ? new[] { path } : [path, "--level", selector];
        var parsed = command.Parse(args);
        Assert.Empty(parsed.Errors);
        var exitCode = await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);
        Assert.True(exitCode == 0, output.ToString());
        Assert.True(captured);
    }

    [CorpusFact]
    public async Task ExactSceneEntryKeepsItsOwnArchiveReference()
    {
        var path = GetInput(Xbox, "data/pre/DJscn.prx");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var selected = false;
        var command = MeshRenderCommand.Create(async (options, _, token) =>
        {
            Assert.Null(options.LevelName);
            await using var input = MeshRenderArchiveInput.Open(options.Input, options.EntryPath!, CliHelp.Catalog, token);
            Assert.Equal("levels/DJ/DJ.scn.xbx", input.GetReference(input.Source).Path, ignoreCase: true);
            Assert.True(Thug2XbxPackedParkCatalog.TryResolve(input.Source, out var resolved, token));
            Assert.NotNull(resolved);
            Assert.Same(input.Source, resolved.LevelSource);
            selected = true;
        }, output);
        var parsed = command.Parse([path, "--entry", @"levels\DJ\DJ.scn.xbx"]);
        Assert.Empty(parsed.Errors);
        var exitCode = await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);
        Assert.True(exitCode == 0, output.ToString());
        Assert.True(selected);
    }

    [CorpusFact]
    public void SelectedPackageRejectsForeignParkConflictingOptionsAndSkyAsMain()
    {
        var path = GetInput(Xbox, "data/pre/DJscn.prx");
        var token = TestContext.Current.CancellationToken;
        var options = new MeshRenderOptions(path, null, 32, null, 5, null, null, null, null) { LevelName = "DJ" };
        MeshRenderCommand.Validate(options);
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { EntryPath = "levels/DJ/DJ.scn.xbx" }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { SkaterId = "hawk" }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { IncludeLevelObjects = false }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { TexturePath = path }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { LevelName = null, AnimationPath = path }));
        Assert.Throws<InvalidDataException>(() => Thug2ParkRenderInput.Open(path, "Boston", token));
        var sky = GetInput(Xbox, "data/pre/DJscn/levels/DJ_sky/DJ_sky.scn.xbx");
        Assert.Throws<InvalidDataException>(() => Thug2ParkRenderInput.Open(sky, "DJ", token));
    }

    [Fact]
    public void DisplayNamesPreferTheOrdinaryVariantAndMultipleOrdinaryMatchesRequireAStem()
    {
        var ordinary = new LevelMeshCommand.Park("Course", "A", "A.scn.xbx", false);
        var network = new LevelMeshCommand.Park("Course", "A_net", "A_net.scn.xbx", true);
        var other = new LevelMeshCommand.Park("Course", "B", "B.scn.xbx", false);
        Assert.Same(ordinary, LevelMeshCommand.SelectPark([network, ordinary], "course"));
        Assert.Same(network, LevelMeshCommand.SelectPark([ordinary, network], "a_NET"));
        Assert.Throws<InvalidDataException>(() => LevelMeshCommand.SelectPark([ordinary, other], "Course"));
        Assert.Throws<InvalidDataException>(() => LevelMeshCommand.SelectPark([ordinary, other], "Missing"));
    }

    private string GetInput(string release, string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "The retail THUG2 source is unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(release));
        var file = FileSystemAssetSource.FindRelativeFile(root, relative);
        var input = file ?? Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.SkipWhen(!Directory.Exists(input) && !File.Exists(input), "Selected THUG2 input unavailable.");
        return input;
    }
}
