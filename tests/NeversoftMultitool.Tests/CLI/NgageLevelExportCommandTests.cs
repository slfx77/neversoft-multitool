// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NgageLevelExportCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task ListsTheOriginalRegionsAndExportsTheSelectedRegion()
    {
        var archive = NgageStartupFixture.PathToArchive(paths);
        var install = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(archive)!, "..", "..", "..", ".."));
        var fixture = await File.ReadAllBytesAsync(Path.Combine(paths.GoldenFilesDir!, "NgageStartup.json"),
            TestContext.Current.CancellationToken);
        using var reference = JsonDocument.Parse(fixture);
        var expected = reference.RootElement.GetProperty("roots").EnumerateArray()
            .Select(row => row.GetProperty("geometry").GetString()!).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(22, expected.Length);
        var fromArchive = await Run(archive);
        Assert.Equal(fromArchive, await Run(install));
        var rows = fromArchive.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected, rows.Select(row => row.Split('\t')[2]).Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

        const string prefix = "nmt-ngage-level-";
        var destination = Directory.CreateTempSubdirectory(prefix);
        try
        {
            await Run(install, "SkRos_2", "--format", "glb", "-o", destination.FullName);
            var output = Assert.Single(destination.GetFiles("*.glb"));
            Assert.Equal("SkRos_2.glb", output.Name, ignoreCase: true);
            var model = ModelRoot.Load(output.FullName);
            Assert.NotEmpty(model.LogicalImages);
            Assert.Contains(model.LogicalMeshes, mesh => mesh.Primitives.Count > 0);
        }
        finally
        {
            TestDirectoryCleanup.Delete(destination.FullName, Path.GetTempPath(), prefix);
        }
    }

    private static async Task<string> Run(params string[] arguments)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", .. arguments]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        return output.ToString();
    }
}
