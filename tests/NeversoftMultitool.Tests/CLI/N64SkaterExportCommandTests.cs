// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class N64SkaterExportCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task Thps2CartridgeAndFolderListOriginalOutfitsAndExportAlternateHawk()
    {
        var cartridge = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-8-21, N64 - Final)",
            "Tony Hawk's Pro Skater 2 (USA).z64");
        Assert.SkipWhen(cartridge is null, "Retail THPS2 Nintendo 64 cartridge unavailable.");

        var direct = await Run(cartridge);
        Assert.True(direct.Code == 0, direct.Error);
        var folder = await Run(Path.GetDirectoryName(cartridge)!);
        Assert.True(folder.Code == 0, folder.Error);
        Assert.Equal(direct.Output, folder.Output);
        var rows = direct.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(33, rows.Length);
        Assert.Equal(15, rows.Select(row => row.Split('\t')[1]).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("hawk2\tTony Hawk", rows[0]);
        Assert.Equal("hawk2b\tTony Hawk", rows[1]);
        Assert.Contains("secret4\tTony Hawk", rows);
        Assert.Contains("secret3d\tSpider-Man", rows);
        Assert.DoesNotContain(rows, row => row.Contains("Custom Skater", StringComparison.Ordinal));

        var destination = Directory.CreateTempSubdirectory("nmt-n64-skater-");
        try
        {
            var export = await Run(cartridge, "HAWK2B", "--format", "glb", "-o", destination.FullName);
            Assert.True(export.Code == 0, export.Error);
            var output = Assert.Single(destination.GetFiles("*.glb"));
            Assert.Equal("hawk2b.glb", output.Name);
            var model = ModelRoot.Load(output.FullName);
            Assert.Equal(561, model.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                .Sum(primitive => primitive.GetTriangleIndices().Count()));
            Assert.NotEmpty(model.LogicalImages);
            Assert.Empty(model.LogicalAnimations);
        }
        finally
        {
            destination.Delete(recursive: true);
        }
    }

    private static async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", .. args]);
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
