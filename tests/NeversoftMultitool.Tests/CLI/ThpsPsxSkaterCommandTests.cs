// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Animation;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThpsPsxSkaterCommandTests(TestPaths paths)
{
    private const string Thps1 = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";

    [CorpusTheory]
    [InlineData(Thps1, ThpsPsxRoster.Thps1ExecutableName, 12, "hawk\tTony Hawk", "skater\tPrivate Carrera")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", ThpsPsxRoster.Thps2ExecutableName, 16, "hawk2\tTony Hawk", "secret3\tSpider-Man")]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", ThpsPsxRoster.Thps3ExecutableName, 15, "hawk2\tTony Hawk", "secret2\tWolverine")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", ThpsPsxRoster.Thps4ExecutableName, 15, "hawk2\tTony Hawk", "bam\tBam Margera")]
    public async Task InstallAndExecutableListTheSameStockOutfits(string build, string executableName, int count,
        string first, string last)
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
            Assert.Equal(first, rows[0]);
            Assert.Equal(last, rows[^1]);
        }
    }

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstGamesNamedAndLooseExportsCarryTheOriginalSelectionClip(bool named)
    {
        var executable = paths.FindSampleFile(Thps1, ThpsPsxRoster.Thps1ExecutableName);
        Assert.SkipWhen(executable is null, "The US THPS1 PlayStation executable is unavailable.");
        var model = Path.Combine(Path.GetDirectoryName(executable)!, "CD", "hawk.psx");
        Assert.SkipWhen(!named && !File.Exists(model), "The extracted THPS1 gameplay model is unavailable.");
        var output = Directory.CreateTempSubdirectory("nmt-thps1-skater-");
        try
        {
            string[] arguments = named
                ? ["mesh", "skater", executable, "hawk", "-o", output.FullName]
                : ["mesh", model, "-o", output.FullName];
            var parsed = Program.BuildRootCommand().Parse(arguments);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            var saved = ModelRoot.Load(Path.Combine(output.FullName, "hawk.glb"));
            var action = Assert.Single(saved.LogicalAnimations);
            Assert.Equal(PsxSkaterSelectPose.ClipName, action.Name);
            // 29 whole frames stepped at 30 Hz; the written end key holds frame 28 for its tick.
            Assert.Equal(29f / 30, action.Duration, 5);
            Assert.All(action.Channels, static channel => Assert.Equal(AnimationInterpolationMode.STEP,
                channel.TargetNodePath == PropertyPath.rotation
                    ? channel.GetRotationSampler().InterpolationMode
                    : channel.GetTranslationSampler().InterpolationMode));
            Assert.Equal(19, Assert.Single(saved.LogicalSkins).JointsCount);
            Assert.NotEmpty(saved.LogicalImages);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}
