using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps3ProProfilesCommandTests(TestPaths paths)
{
    [CorpusFact]
    public void RetailRosterListsAllProfilesAndResolvesTonysSelectedOutfitAndBoard()
    {
        var build = paths.ResolveBuildName("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)");
        var profile = Path.Combine(paths.SampleBuildsDir ?? "", build, "SKATE3", "Scripts", "skater_profile.qb");
        Assert.SkipWhen(paths.SampleBuildsDir is null || !File.Exists(profile), "THPS3 PS2 retail profile scripts are unavailable.");
        var command = CasCommand.Create();
        var list = Invoke(command, "profiles", profile);
        Assert.Equal(0, list.ExitCode);
        var lines = list.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(23, lines.Length);
        Assert.StartsWith("hawk\tTony Hawk\t", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("custom\tCustom Skater\t", lines[^1], StringComparison.Ordinal);

        var selected = Invoke(command, "profiles", profile, "--skater", "hawk");
        Assert.Equal(0, selected.ExitCode);
        foreach (var expected in new[] { "Tony Hawk (hawk)", "models/skater_m/skater_m.skn", "shirt_sstshirt.skn",
                     "pant_cargoshorts.skn", "CS_NH_hawk_shirt.png", "CS_NH_hawk_shorts.png", "cs_nh_hawk_shoe.png",
                     "Birdman Crest", "textures/boards/HawkG01.png", "textures/boards/HawkB01.png" })
        {
            Assert.Contains(expected, selected.Output, StringComparison.OrdinalIgnoreCase);
        }

        var missing = Invoke(command, "profiles", profile, "--skater", "missing_profile");
        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("missing_profile", missing.Error, StringComparison.Ordinal);
    }

    private static (int ExitCode, string Output, string Error) Invoke(Command command, params string[] args)
    {
        var parsed = command.Parse(args);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = parsed.Invoke(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        });
        return (exit, output.ToString(), error.ToString());
    }
}
