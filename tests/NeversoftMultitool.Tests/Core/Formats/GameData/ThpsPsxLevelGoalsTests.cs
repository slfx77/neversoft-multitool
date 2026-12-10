// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>The career goals of the fixed THPS2 and THPS3 parks, read from the US PlayStation executables.</summary>
public sealed class ThpsPsxLevelGoalsTests(TestPaths paths)
{
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
    private const string Thps3 = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";

    /// <summary>The Hangar's ten goals with their cash, and the medal goals of the SkateStreet competition.</summary>
    [Fact]
    public void Thps2GoalsCarryTheirCash()
    {
        var parks = ThpsPsxLevelGoals.Read(Read(Thps2, "SLUS_010.66"));

        Assert.Equal(10, parks.Count);
        Assert.All(parks, goals => Assert.Equal(ThpsPsxLevelGoals.GoalCount, goals.Count));
        var hangar = parks[0];
        Assert.Equal(
        [
            "High Score - 10,000", "Pro Score - 25,000", "SICK Score! - 75,000", "Collect S-K-A-T-E", "Barrel Hunt",
            "Collect 5 Pilot Wings", "Nosegrind Over The Pipe", "Hit 3 Hangtime Gaps", "Find The Secret Tape",
            "100% Goals and Cash"
        ], hangar.Select(static goal => goal.Text));
        Assert.Equal(new int?[] { 100, 200, 500, 150, 150, 250, 150, 150, 150, 200 },
            hangar.Select(static goal => goal.Cash));
        Assert.Equal(Enumerable.Range(0, 10), hangar.Select(static goal => goal.Index));
        Assert.Equal(new ThpsPsxLevelGoal(4, "Barrel Hunt", 4, 5, "BARRELS", 150), hangar[4]);
        Assert.Equal(new ThpsPsxLevelGoal(0, "High Score - 10,000", 0, 10000, null, 100), hangar[0]);
        Assert.Equal(["BRONZE MEDAL", "SILVER MEDAL", "GOLD MEDAL"], parks[5].Take(3).Select(static goal => goal.Text));
        Assert.Equal(new int?[] { 4000, 15000, 19000 }, parks[5].Take(3).Select(static goal => goal.Cash));
        // Chopper Drop has no goals: every record is kind 8 with an empty text.
        Assert.All(parks[8], goal => Assert.Equal((string.Empty, 8u), (goal.Text, goal.Kind)));
    }

    /// <summary>THPS3 keeps the record shape, but its goal screen prints no amount.</summary>
    [Fact]
    public void Thps3GoalsHaveNoCash()
    {
        var parks = ThpsPsxLevelGoals.Read(Read(Thps3, "SLUS_014.19"));

        Assert.Equal(9, parks.Count);
        Assert.Equal(new ThpsPsxLevelGoal(4, "Valves Unjammed", 4, 5, "VALVES", null), parks[0][4]);
        Assert.Equal("100% Goals, Stats, and Decks", parks[0][9].Text);
        Assert.All(parks.SelectMany(static goals => goals), goal => Assert.Null(goal.Cash));
    }

    /// <summary>Executables without the 0x174-byte park rows have no goals.</summary>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85")]
    [InlineData("Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75")]
    public void OtherExecutablesHaveNoGoals(string build, string executable) =>
        Assert.Empty(ThpsPsxLevelGoals.Read(Read(build, executable)));

    private byte[] Read(string build, string executable)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} is unavailable.");
        return File.ReadAllBytes(path!);
    }
}
