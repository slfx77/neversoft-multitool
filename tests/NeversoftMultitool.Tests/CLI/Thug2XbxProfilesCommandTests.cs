// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thug2XbxProfilesCommandTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Underground 2 (2004-10-5, PC - Final)", "Installed/Tony Hawk's Underground 2/Game")]
    [InlineData("Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)", "data/pre/qb_scripts.prx")]
    public void FrontendOrderAndNamedOutfitComeFromTheSelectedGame(string buildName, string relativePath)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original Underground 2 builds unavailable.");
        var game = Path.Combine(paths.SampleBuildsDir, paths.ResolveBuildName(buildName));
        Assert.SkipUnless(Directory.Exists(game), $"The original {buildName} is unavailable.");
        var input = Path.Combine(game, relativePath);
        Assert.True(File.Exists(input) || Directory.Exists(input), input);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(0, CasProfilesCommand.Write(input, null, output, error, token));
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(19, lines.Length);
        Assert.Equal("Custom Skater", lines[1].Split('\t')[1]);
        Assert.Equal("Tony Hawk", lines[2].Split('\t')[1]);
        Assert.Equal("Bob Burnquist", lines[3].Split('\t')[1]);
        Assert.Equal("Secret Skaters", lines[^1].Split('\t')[1]);

        output.GetStringBuilder().Clear();
        Assert.Equal(0, CasProfilesCommand.Write(input, "hawk", output, error, token));
        var tony = output.ToString().Replace('\\', '/');
        foreach (var asset in new[] { "skater_hawk", "board_default", "BH_hawk01", "Tape_Hawk_01" })
        {
            Assert.Contains(asset, tony, StringComparison.OrdinalIgnoreCase);
        }

        output.GetStringBuilder().Clear();
        Assert.Equal(0, CasProfilesCommand.Write(input, "burnquist", output, error, token));
        Assert.Contains("Burnquist_scale_info", output.ToString(), StringComparison.OrdinalIgnoreCase);

        var franklin = lines.Select(line => line.Split('\t')).Single(fields => fields[1] == "Ben Franklin")[0];
        output.GetStringBuilder().Clear();
        Assert.Equal(0, CasProfilesCommand.Write(input, franklin, output, error, token));
        Assert.Contains("models/", output.ToString().Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Unresolved", output.ToString(), StringComparison.OrdinalIgnoreCase);

        output.GetStringBuilder().Clear();
        Assert.Equal(0, CasProfilesCommand.Write(input, "ped", output, error, token));
        Assert.Equal(2, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.DoesNotContain("sparrow", output.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(error.ToString());
    }
}
