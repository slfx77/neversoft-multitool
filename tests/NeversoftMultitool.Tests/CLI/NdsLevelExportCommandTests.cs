// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NdsLevelExportCommandTests(TestPaths paths)
{
    private const string Sk8landBuild = "Tony Hawk's American Sk8land (2005-10-1, DS - Final)";
    private const string Sk8landRom = "Tony Hawk's American Sk8land (USA).nds";

    [CorpusTheory]
    [InlineData(Sk8landBuild, Sk8landRom, 8)]
    [InlineData("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)", "Tony Hawk's Downhill Jam (USA).nds", 7)]
    [InlineData("Tony Hawk's Proving Ground (2007-8-13, DS - Final)", "Tony Hawk's Proving Ground (USA).nds", 8)]
    public async Task CartridgeAndInstallationListTheSameNamedLevels(string build, string file, int count)
    {
        var cartridge = Retail(build, file);
        var direct = await Run(cartridge);
        var folder = await Run(Path.GetDirectoryName(cartridge)!);
        Assert.True(direct.Code == 0, direct.Error);
        Assert.True(folder.Code == 0, folder.Error);
        Assert.Equal(direct.Output, folder.Output);
        var rows = Lines(direct.Output);
        Assert.Equal(count, rows.Length);
        Assert.Equal(count, rows.Select(row => row.Split('\t')[1]).Distinct(StringComparer.Ordinal).Count());
        Assert.All(rows, row => Assert.Equal(3, row.Split('\t').Length));
        Assert.Contains(rows, row => row.StartsWith("Frontend\t", StringComparison.Ordinal));
        if (build == Sk8landBuild)
        {
            Assert.Contains(rows, row => row.StartsWith("Level_Alcatraz\tLevel_Alcatraz\t", StringComparison.Ordinal));
        }
    }

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedAlcatrazReopensWithTerrainSkyTexturesAndRequestedLayers(bool terrainOnly)
    {
        var cartridge = Retail(Sk8landBuild, Sk8landRom);
        var directory = Directory.CreateTempSubdirectory("nmt-ds-level-");
        try
        {
            var destination = Path.Combine(directory.FullName, "chosen output");
            var input = terrainOnly ? Path.GetDirectoryName(cartridge)! : cartridge;
            string[] flags = terrainOnly ? ["--no-level-objects", "--collision-overlay"] : [];
            var result = await Run(input, [terrainOnly ? "Level_Alcatraz_Visual" : "Alcatraz",
                "--format", "glb", "-o", destination, .. flags]);
            Assert.True(result.Code == 0, result.Error);
            var path = Assert.Single(Directory.GetFiles(destination, "*.glb"));
            Assert.Equal("Level_Alcatraz.glb", Path.GetFileName(path));
            Assert.Contains(path, result.Output, StringComparison.Ordinal);
            var model = ModelRoot.Load(path);
            Assert.NotEmpty(model.LogicalImages);
            Assert.NotEmpty(model.LogicalTextures);
            Assert.Contains(model.LogicalMeshes, mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal));
            Assert.Contains(model.LogicalMeshes, mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
            Assert.True(model.LogicalMeshes.Count > 2);
            // Every composed part remains reachable, rather than exporting only the first scene node.
            Assert.All(model.LogicalMeshes, mesh => Assert.Contains(model.LogicalNodes, node => ReferenceEquals(node.Mesh, mesh)));
            Assert.Equal(!terrainOnly, model.LogicalMeshes.Any(mesh => mesh.Name.StartsWith("entity_", StringComparison.Ordinal)));
            Assert.Equal(terrainOnly, model.LogicalMeshes.Any(mesh => mesh.Name.StartsWith("collision_overlay", StringComparison.Ordinal)));
            Assert.True(model.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                .Sum(primitive => primitive.GetTriangleIndices().Count()) > 1000);
            Assert.Empty(Directory.GetFiles(destination, "*.blend"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [CorpusTheory]
    [InlineData("missing-level", "glb")]
    [InlineData("Alcatraz", "not-a-format")]
    public async Task InvalidSelectionOrFormatPublishesNothing(string level, string format)
    {
        var directory = Directory.CreateTempSubdirectory("nmt-ds-level-refusal-");
        try
        {
            var output = Path.Combine(directory.FullName, "unpublished");
            var result = await Run(Retail(Sk8landBuild, Sk8landRom), level, "--format", format, "-o", output);
            Assert.Equal(1, result.Code);
            Assert.Empty(result.Output);
            Assert.NotEmpty(result.Error);
            Assert.False(Directory.Exists(output));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [CorpusTheory]
    [InlineData("blend")]
    [InlineData("both")]
    public async Task BlenderFormatsUseTheSuppliedHelperAndKeepTheOrdinaryFailureContract(string format)
    {
        var directory = Directory.CreateTempSubdirectory("nmt-ds-level-blender-");
        try
        {
            var output = Path.Combine(directory.FullName, "output");
            var helper = Path.Combine(directory.FullName, "missing-blender");
            var result = await Run(Retail(Sk8landBuild, Sk8landRom), "Alcatraz", "--format", format,
                "--blender-helper", helper, "-o", output);
            Assert.Equal(1, result.Code);
            Assert.NotEmpty(result.Error);
            Assert.Contains(helper, result.Error, StringComparison.Ordinal);
            Assert.Empty(Directory.Exists(output) ? Directory.GetFiles(output, "*.blend") : []);
            // 'both' publishes the independently completed GLB under the ordinary exporter contract.
            var glbs = Directory.Exists(output) ? Directory.GetFiles(output, "*.glb") : [];
            Assert.Equal(format == "both" ? 1 : 0, glbs.Length);
            foreach (var glb in glbs)
            {
                Assert.NotEmpty(ModelRoot.Load(glb).LogicalMeshes);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void DiscoveryIsScopedCaseInsensitiveAndCancellable()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-ds-discovery-");
        try
        {
            var nested = Directory.CreateDirectory(Path.Combine(directory.FullName, "original"));
            var first = Path.Combine(directory.FullName, "first.NDS");
            var second = Path.Combine(nested.FullName, "second.nds");
            File.WriteAllBytes(first, []);
            File.WriteAllBytes(second, []);
            File.WriteAllBytes(Path.Combine(nested.FullName, "unrelated.gob"), []);
            Assert.Equal(new[] { first, second }.Order(StringComparer.Ordinal),
                NdsLevelExportCommand.FindCartridges(directory.FullName, TestContext.Current.CancellationToken));
            Assert.Equal(new[] { first }, NdsLevelExportCommand.FindCartridges(first, TestContext.Current.CancellationToken));
            Assert.Empty(NdsLevelExportCommand.FindCartridges(Path.Combine(nested.FullName, "unrelated.gob"),
                TestContext.Current.CancellationToken));
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.False(NdsLevelExportCommand.TryRun(directory.FullName, null,
                new LevelMeshCommand.ExportOptions(Path.Combine(directory.FullName, "unpublished"), "glb", null, true, false),
                new InvocationConfiguration { Output = output, Error = error }, TestContext.Current.CancellationToken));
            Assert.Empty(output.ToString());
            Assert.Empty(error.ToString());
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                NdsLevelExportCommand.FindCartridges(directory.FullName, cancellation.Token));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Alcatraz")]
    [InlineData("level_alcatraz")]
    [InlineData("Level_Alcatraz_Visual")]
    public void SelectorAcceptsAuthoredNamesButNeverChoosesBetweenCartridges(string selector)
    {
        var first = new NdsLevelCatalog.Level(1, "Level_Alcatraz_Visual", null!, 2, 2, 2);
        var other = new NdsLevelCatalog.Level(2, "Level_Hollywood_Visual", null!, 2, 2, 2);
        var selected = NdsLevelExportCommand.Select([(first, "first.nds"), (other, "other.nds")], selector);
        Assert.Same(first, Assert.Single(selected).Level);
        var failure = Assert.Throws<InvalidDataException>(() =>
            NdsLevelExportCommand.Select([(first, "first.nds"), (first, "second.nds")], selector));
        Assert.Contains("first.nds", failure.Message, StringComparison.Ordinal);
        Assert.Contains("second.nds", failure.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => NdsLevelExportCommand.Select([(other, "other.nds")], selector));
    }

    private string Retail(string build, string file)
    {
        var path = paths.FindSampleFile(build, file);
        Assert.SkipWhen(path is null, "The original DS cartridge is unavailable.");
        return path;
    }

    private static string[] Lines(string value) => value.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

    private static async Task<(int Code, string Output, string Error)> Run(string input, params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", input, .. args]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
