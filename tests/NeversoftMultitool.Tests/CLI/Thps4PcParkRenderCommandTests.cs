// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Tests.Helpers;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4PcParkRenderCommandTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("install", "College", "sch")]
    [InlineData("game", "sk4ed", "sk4ed")]
    [InlineData("data", "SK4ED2", "sk4ed2")]
    [InlineData("executable", "San Francisco", "sf2")]
    [InlineData("manifest", "Motox", "motox")]
    [InlineData("main", "College", "sch")]
    public async Task SelectsTheOriginalMainAndExportStem(string route, string name, string stem)
    {
        var token = TestContext.Current.CancellationToken;
        var executable = GetExecutable();
        var manifest = Thps4PcParkCatalog.FindManifest(executable)!;
        var park = Assert.Single(Thps4PcParkCatalog.Read(manifest, token), row => row.LevelStem == stem);
        var game = Path.GetDirectoryName(executable)!;
        var input = route switch
        {
            "install" => Directory.GetParent(game)!.FullName,
            "game" => game,
            "data" => Directory.GetParent(Path.GetDirectoryName(manifest)!)!.FullName,
            "executable" => executable,
            "manifest" => manifest,
            "main" => park.ScenePath,
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var opened = false;
        var command = MeshRenderCommand.Create(async (options, _, ct) =>
        {
            var selected = NamedParkRenderInput.Open(options.Input, options.LevelName, ct);
            await using var owner = selected.Inputs;
            Assert.Null(selected.Archive);
            var source = Assert.IsType<FileSystemAssetSource>(selected.Scene);
            Assert.Equal(park.ScenePath, source.FileSystemPath);
            Assert.Equal(stem, options.GetOutputStem(source.EntryName), ignoreCase: true);
            Assert.True(Thps4PcLevelManifest.TryResolve(park.ScenePath, out var original));
            Assert.NotNull(original);
            Assert.Equal(manifest, original.ManifestPath, ignoreCase: true);
            Assert.Equal(park.SkyScenePath, original.SkyScenePath, ignoreCase: true);
            Assert.Equal(park.OuterShellScenePath, original.OuterShellScenePath, ignoreCase: true);
            opened = true;
        }, output);
        var parsed = command.Parse([input, "--level", name]);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, token);
        Assert.True(code == 0, output.ToString());
        Assert.True(opened);
    }

    [CorpusFact]
    public void RepeatedTitleRequiresAStemAndAnExplicitSceneStaysWithItsOwner()
    {
        var token = TestContext.Current.CancellationToken;
        var executable = GetExecutable();
        var failure = Assert.Throws<InvalidDataException>(() => NamedParkRenderInput.Open(executable, "Created Park", token));
        Assert.Contains("sk4ed, sk4ed2", failure.Message, StringComparison.OrdinalIgnoreCase);
        var college = Assert.Single(Thps4PcParkCatalog.Read(executable, token), park => park.LevelStem == "sch");
        Assert.Throws<InvalidDataException>(() => NamedParkRenderInput.Open(college.ScenePath, "Alcatraz", token));
        Assert.NotNull(college.SkyScenePath);
        Assert.Throws<InvalidDataException>(() => NamedParkRenderInput.Open(college.SkyScenePath, "College", token));
    }

    [Fact]
    public void WholeParkSelectionRequiresItsMenuAndOriginalCompanions()
    {
        const string prefix = "thps4-pc-park-render-";
        var root = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var executable = Path.Combine(root.FullName, "Skate4.exe");
            var scripts = root.CreateSubdirectory(Path.Combine("data", "scripts"));
            File.WriteAllBytes(executable, []);
            File.WriteAllBytes(Path.Combine(scripts.FullName, "Levels.qb"), []);
            var options = new MeshRenderOptions(executable, null, 128, null, 32, null, null, null, null);
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options));
            var named = options with { LevelName = "College" };
            MeshRenderCommand.Validate(named);
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(named with { EntryPath = "other" }));
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(named with { TexturePath = executable }));
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(named with { IncludeLevelObjects = false }));
        }
        finally
        {
            TestDirectoryCleanup.Delete(root.FullName, Path.GetTempPath(), prefix);
        }
    }

    private string GetExecutable()
    {
        var executable = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)", "Skate4.exe");
        Assert.SkipWhen(executable is null, "The THPS4 Windows installation is unavailable.");
        return executable;
    }
}
