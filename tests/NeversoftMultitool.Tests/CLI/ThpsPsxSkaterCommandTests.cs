// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThpsPsxSkaterCommandTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", ThpsPsxRoster.Thps2ExecutableName, 16, "secret3\tSpider-Man")]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", ThpsPsxRoster.Thps3ExecutableName, 15, "secret2\tWolverine")]
    public async Task InstallAndExecutableListTheSameStockOutfits(string build, string executableName, int count, string last)
    {
        var exe = paths.FindSampleFile(build, executableName);
        Assert.SkipWhen(exe is null, "The US PlayStation executable is unavailable.");
        var command = Program.BuildRootCommand();
        foreach (var source in new[] { exe, Path.GetDirectoryName(exe)! })
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var parsed = command.Parse(["mesh", "skater", source]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { Output = output, EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            var rows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(count, rows.Length);
            Assert.Equal("hawk2\tTony Hawk", rows[0]);
            Assert.Equal(last, rows[^1]);
        }
    }
}
