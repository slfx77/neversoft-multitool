// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4PcLevelCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task InstallFolderListsNamedParksWithTheirSelectableGeometryStems()
    {
        var result = await RunFromInstall();
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        var lines = result.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(13, lines.Length);
        Assert.Contains(lines, line => line.Equals("College\tsch\tschscn.dat", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, lines.Count(line => line.StartsWith("Created Park\t", StringComparison.OrdinalIgnoreCase)));
    }

    [CorpusFact]
    public async Task DuplicateParkNameReportsBothStemsBeforeExport()
    {
        var result = await RunFromInstall("Created Park");
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains("sk4ed, sk4ed2", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(int ExitCode, string Output, string Error)> RunFromInstall(params string[] arguments)
    {
        const string build = "Tony Hawk's Pro Skater 4 (2003-7-18, PC - Final)";
        var executable = paths.FindSampleFile(build, "Skate4.exe");
        Assert.SkipWhen(executable is null, "The THPS4 Windows install is unavailable.");
        var root = Directory.GetParent(Path.GetDirectoryName(executable)!)!.FullName;
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", root, .. arguments]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var config = new InvocationConfiguration { Output = output, Error = error, EnableDefaultExceptionHandler = false };
        var exit = await parsed.InvokeAsync(config, TestContext.Current.CancellationToken);
        return (exit, output.ToString(), error.ToString());
    }
}
