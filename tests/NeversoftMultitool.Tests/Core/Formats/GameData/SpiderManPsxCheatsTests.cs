// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.GameData;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

/// <summary>The cheat words of Spider-Man and Spider-Man 2, read from the PlayStation executables.</summary>
public sealed class SpiderManPsxCheatsTests(TestPaths paths)
{
    /// <summary>The final's 23 rows, the count its lookup at 0x8006F7EC states.</summary>
    [Fact]
    public void SpiderManFinalHasItsTwentyThreeCheats()
    {
        var cheats = SpiderManPsxCheats.Read(Read("Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75"));

        Assert.Equal(
        [
            ("DCSTUR", "full health"), ("EEL NATS", "everything"), ("LLADNEK", "debug info"),
            ("STRUDL", "webbing"), ("DULUX", "big head"), ("RULUR", "j james jewett"),
            ("BLKSPIDR", "symbiote spidey costume"), ("TWNTYNDN", "spidey 2099 costume"),
            ("S COSMIC", "Captain Universe Costume"), ("PARALLEL", "Spidey Unlimited Costume"),
            ("LETTER S", "Scarlet Spider Costume"), ("AMZBGMAN", "Amazing Bag Man Costume"),
            ("MJS STUD", "Peter Parker Costume"), ("ALMSTPKR", "Quick Change Costume"),
            ("CGOSSETT", "Storyboard Viewer"), ("ALLSIXCC", "Game Comic Covers"), ("XCLSIOR", "Level Select"),
            ("CMC BUFF", "Comic Collection"), ("WATCH EM", "Movie Viewer"), ("CVIEW EM", "Character Viewer"),
            ("GBHSRSPM", "What If Contest"), ("RUSTCRST", "invulnerable"), ("BNREILLY", "Ben Reilly Costume")
        ], cheats.Select(static cheat => (cheat.Code, cheat.Effect)));
        Assert.Equal(Enumerable.Range(0, 23), cheats.Select(static cheat => cheat.Index));
    }

    /// <summary>Spider-Man 2's ten rows, the count its lookup at 0x8007AC50 states.</summary>
    [Fact]
    public void SpiderMan2HasItsTenCheats()
    {
        var cheats = SpiderManPsxCheats.Read(
            Read("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "SLES_036.23"));

        Assert.Equal(
        [
            ("DRILHERE", "Debug Mode"), ("AUNTMAY", "Everything"), ("VVHISCRS", "VV High Scores"),
            ("STACEYD", "Big Feet"), ("VVISIONS", "What If"), ("WASHMCHN", "Unlock Costumes"),
            ("DRKROOM", "Unlock Gallery"), ("NONJYMNT", "Unlock Levels"), ("CEREBRA", "Unlock Training"),
            ("ALIEN", "Big Head")
        ], cheats.Select(static cheat => (cheat.Code, cheat.Effect)));
    }

    /// <summary>
    ///     The June prototype's table starts with codes that name no effect, holds three-letter and nine-letter
    ///     codes, and stops at the 31 rows its lookup at 0x80072084 states.
    /// </summary>
    [Fact]
    public void JunePrototypeKeepsItsUnnamedCheats()
    {
        var cheats = SpiderManPsxCheats.Read(Read("Spider-Man (2000-6-12, PSX - Prototype)", "PSX.EXE"));

        Assert.Equal(31, cheats.Count);
        Assert.Equal(new SpiderManPsxCheat(0, "SCUDXS", string.Empty), cheats[0]);
        Assert.Equal(new SpiderManPsxCheat(2, "SUX", string.Empty), cheats[2]);
        Assert.Equal(new SpiderManPsxCheat(29, "RUSTCRUST", "invulnerable"), cheats[29]);
        Assert.Equal(new SpiderManPsxCheat(30, "STTRU", "What If Contest"), cheats[30]);
    }

    /// <summary>
    ///     The THPS high-score initials share the two-pointer shape but carry no lowercase text, and the April
    ///     prototype lists codes without effects.
    /// </summary>
    [Theory]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73")]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66")]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85")]
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", "PSX.EXE")]
    public void OtherExecutablesHaveNoCheatTable(string build, string executable) =>
        Assert.Empty(SpiderManPsxCheats.Read(Read(build, executable)));

    private byte[] Read(string build, string executable)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} is unavailable.");
        return File.ReadAllBytes(path!);
    }
}
