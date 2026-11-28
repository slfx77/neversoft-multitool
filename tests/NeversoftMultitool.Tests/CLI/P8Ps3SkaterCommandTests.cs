// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8Ps3SkaterCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task OriginalInstallAndScriptPackageListTheSameSkaterIdsAndNames()
    {
        var install = Install();
        var package = Path.Combine(install, "PS3_GAME", "USRDIR", "DATA", "PAK", "qb.pak.ps3");
        var fromInstall = await ListAsync(install);
        var fromPackage = await ListAsync(package);

        Assert.Equal(fromInstall, fromPackage);
        Assert.Contains(fromInstall, row => row.Equals("hawk\tTony Hawk", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(fromInstall.Length, fromInstall.Select(row => row.Split('\t')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [CorpusFact]
    public void NamedCaptureAcceptsTheInstallAndRejectsAnUnrelatedLooseAnimation()
    {
        var original = new MeshRenderOptions(Install(), null, 128, null, 10, null, null, null, null)
        {
            SkaterId = "hawk"
        };
        MeshRenderCommand.Validate(original);
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(original with { AnimationPath = "unrelated.ska" }));
    }

    private static async Task<string[]> ListAsync(string input)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", input]);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        return output.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    private string Install()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original Project 8 PS3 install unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName("Tony Hawk's Project 8 (2006-10-6, PS3 - Final)"));
        Assert.SkipUnless(Directory.Exists(install), "Original Project 8 PS3 install unavailable.");
        return install;
    }
}
