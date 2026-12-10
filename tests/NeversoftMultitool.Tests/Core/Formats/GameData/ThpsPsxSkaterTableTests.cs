// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>Checks the skater tables read from the PlayStation Tony Hawk's Pro Skater executables.</summary>
public sealed class ThpsPsxSkaterTableTests(TestPaths paths)
{
    private const string Thps1 = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>Each build's table is found once, with its layout and its first and last skater.</summary>
    [Theory]
    [InlineData(Thps1, "SLUS_008.60", (int)ThpsPsxSkaterLayout.Thps1, 11, "Officer Dick")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "SLUS_900.86",
        (int)ThpsPsxSkaterLayout.Thps2Prototype, 14, "Created Skater")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-6-2, PSX - Prototype)", "SLUS_900.86",
        (int)ThpsPsxSkaterLayout.Thps2Prototype, 14, "Created Skater")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE", (int)ThpsPsxSkaterLayout.Thps2Demo, 14,
        "Created Skater")]
    [InlineData(Thps2, "SLUS_010.66", (int)ThpsPsxSkaterLayout.Retail, 20, "Spider-Man")]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", (int)ThpsPsxSkaterLayout.Retail, 18,
        "Wolverine")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", (int)ThpsPsxSkaterLayout.Retail, 18,
        "Bam Margera")]
    public void EachBuildHasOneTable(string build, string executable, int layout, int count,
        string last)
    {
        var skaters = Read(build, executable, out var found);

        Assert.Equal((ThpsPsxSkaterLayout)layout, found);
        Assert.Equal(count, skaters.Count);
        Assert.Equal(Enumerable.Range(0, count), skaters.Select(skater => skater.Index));
        Assert.Equal("Tony Hawk", skaters[0].Name);
        Assert.Equal(last, skaters[^1].Name);
        Assert.All(skaters, skater => Assert.Equal(8, skater.Decks.Count));
    }

    /// <summary>Executables without a skater table, or with a row this reader does not know, give none.</summary>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "PSX.EXE")]
    [InlineData("Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75")]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73")]
    public void OtherExecutablesHaveNoTable(string build, string executable)
    {
        Assert.Empty(Read(build, executable, out var found));
        Assert.Null(found);
    }

    /// <summary>THPS1's row: its select screen's four bars, six profile lines and decks unlocked by tapes.</summary>
    [Fact]
    public void Thps1RowsCarryBarsProfileAndDeckUnlocks()
    {
        var skaters = Read(Thps1, "SLUS_008.60", out _);

        var hawk = skaters[0];
        Assert.Equal(["hawk", "hawk", "hawk_fe"], hawk.Models);
        Assert.Equal(new ThpsPsxSkaterBars(3, 7, 7, 4), hawk.Bars);
        Assert.Equal(new ThpsPsxSkaterProfile("31", "USA", "Carlsbad", "16", "Goofy", "6'2"), hawk.Profile);
        Assert.Equal(new ThpsPsxSkaterDeck("Falcon 2", "b1hawk02.bmp", 0, new ThpsPsxSkaterBars(0, 0, 0, 0)),
            hawk.Decks[0]);
        Assert.Equal(new ThpsPsxSkaterDeck("Evil Cat 2", "b1hawk03.bmp", 3, new ThpsPsxSkaterBars(1, 1, 1, 1)),
            hawk.Decks[2]);
        Assert.Equal([0, 0, 3, 7, 10, 15, 21, 24], hawk.Decks.Select(deck => deck.TapesToUnlock!.Value));
        Assert.Empty(hawk.Abilities);
        Assert.Null(hawk.Style);
        Assert.Null(hawk.ShortName);
        Assert.Null(hawk.Portrait);
        Assert.Empty(hawk.Biography);
        Assert.Null(hawk.AvailableAtStart);
        Assert.Equal("Regular", skaters[1].Profile!.Stance);
        Assert.Equal("undisclosed", skaters[9].Profile!.Age);
    }

    /// <summary>Retail THPS2's row: abilities, style, stance, portrait, biography and the secret skaters.</summary>
    [Fact]
    public void Thps2RowsCarryAbilitiesStyleStanceAndBiography()
    {
        var skaters = Read(Thps2, "SLUS_010.66", out _);

        var hawk = skaters[0];
        Assert.Equal("Tony", hawk.ShortName);
        Assert.Equal(["hawk2", "hawk2_L", "hawk2b", "hawk2b_L", "secret4", "secre4_L"], hawk.Models);
        Assert.Equal([7, 5, 2, 6, 8, 5, 3, 3, 6, 5], hawk.Abilities);
        Assert.Equal(ThpsPsxSkaterStyle.Vert, hawk.Style);
        Assert.Equal(ThpsPsxSkaterStance.Goofy, hawk.Stance);
        Assert.Equal("s2face5.bmp", hawk.Portrait);
        Assert.Equal(10, hawk.Biography.Count);
        Assert.Equal("Possibly the most", hawk.Biography[0]);
        Assert.Equal("vaunted 900.", hawk.Biography[^1]);
        Assert.Equal(new ThpsPsxSkaterDeck("Full Skull 99", "s2dBi01a.bmp", null, null), hawk.Decks[0]);
        Assert.Null(hawk.Bars);
        Assert.Null(hawk.Profile);
        Assert.True(hawk.AvailableAtStart);

        Assert.Equal((ThpsPsxSkaterStyle.AllAround, ThpsPsxSkaterStance.Regular),
            (skaters[1].Style!.Value, skaters[1].Stance!.Value));
        Assert.Equal((ThpsPsxSkaterStyle.Street, ThpsPsxSkaterStance.Regular),
            (skaters[7].Style!.Value, skaters[7].Stance!.Value));
        Assert.Equal(["Officer Dick", "Private Carrera", "Spider-Man"],
            skaters.Where(skater => skater.AvailableAtStart == false).Select(skater => skater.Name));
        Assert.Equal(4, skaters.Count(skater => skater.Models.All(model => model == "error")));
    }

    /// <summary>The March 2000 prototype keeps THPS1's bars beside the ability bytes; only Hawk's are filled.</summary>
    [Fact]
    public void Thps2PrototypeRowsCarryBarsAndAbilities()
    {
        var skaters = Read("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "SLUS_900.86", out _);

        var hawk = skaters[0];
        Assert.Equal(["hawk2", "hawk2_L", "hawk_fe"], hawk.Models);
        Assert.Equal(new ThpsPsxSkaterBars(3, 7, 7, 4), hawk.Bars);
        Assert.Equal([7, 5, 2, 6, 8, 5, 2, 2, 6, 7], hawk.Abilities);
        Assert.Equal(ThpsPsxSkaterStance.Goofy, hawk.Stance);
        Assert.Equal("s2fhawk.bmp", hawk.Portrait);
        Assert.Equal(new ThpsPsxSkaterDeck("Full Skull 99", "b1hawk07.bmp", 7, new ThpsPsxSkaterBars(2, 1, 1, 2)),
            hawk.Decks[3]);
        Assert.All(skaters.Skip(2), skater => Assert.All(skater.Abilities, value => Assert.Equal(0, value)));
    }

    private IReadOnlyList<ThpsPsxSkater> Read(string build, string executable, out ThpsPsxSkaterLayout? layout)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} is unavailable.");
        return ThpsPsxSkaterTable.Read(File.ReadAllBytes(path!), out layout);
    }
}
