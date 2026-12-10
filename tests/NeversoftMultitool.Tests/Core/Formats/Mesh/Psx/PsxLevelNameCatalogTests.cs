// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>Checks the in-game level names read from original PlayStation executables.</summary>
public sealed class PsxLevelNameCatalogTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Thps2Prototype = "Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)";

    /// <summary>The retail Spider-Man table names its 34 story levels and is not taken for a THPS park.</summary>
    [Fact]
    public void SpiderManNamesItsLevelGeometry()
    {
        var found = paths.FindSampleFile(SpiderMan, "SLUS_008.75");
        Assert.SkipWhen(found is null, "The original Spider-Man PlayStation executable is unavailable.");
        var executable = found!;
        var bytes = File.ReadAllBytes(executable);

        var names = ThpsPsxLevelCatalog.ReadNames(bytes);

        Assert.Equal(34, names.Count);
        Assert.Equal(Enumerable.Range(0, 34), names.Select(name => name.Index));
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes));
        (string File, string Name)[] expected =
        [
            ("l1a1_g.psx", "Get to the Bank!"), ("L1A2_G.PSX", "Bank Approach"), ("l1a4_g.psx", "Stop the Bomb!"),
            ("l2a1_g.psx", "Race to the Bugle"), ("l2a2_g.psx", "Spidey vs. Scorpion!"),
            ("l8a6_g.psx", "Spidey vs. Monster-Ock!")
        ];
        foreach (var (file, name) in expected)
        {
            Assert.True(ThpsPsxLevelCatalog.TryMatchName(names, file, out var match), file);
            Assert.Equal(name, match.Name);
        }
        Assert.False(ThpsPsxLevelCatalog.TryMatchName(names, "l1a1_o.psx", out _));
        Assert.False(ThpsPsxLevelCatalog.TryMatchName(names, "lda1_g.psx", out _));
        Assert.All(names, name => Assert.NotNull(paths.FindSampleFile(SpiderMan, name.GeometryFile)));
        Assert.Equal("Get to the Bank! (l1a1_g.psx)", PsxLevelName.Title(names[0].Name, "l1a1_g.psx"));

        // SYSTEM.CNF beside the extracted CD folder names the executable.
        var install = Path.GetDirectoryName(executable)!;
        Assert.Equal(Path.GetFullPath(executable), Path.GetFullPath(PsxLevelNameInstall.FindExecutable(install)!),
            ignoreCase: true);
        Assert.Equal(names, PsxLevelNameInstall.ReadNames(install, TestContext.Current.CancellationToken));
    }

    /// <summary>The 2000 THPS2 prototype repeats Venice's trigger and closes its table at the demo park.</summary>
    [Fact]
    public void Thps2PrototypeKeepsRepeatedTriggersAndTheFirstNameWins()
    {
        var found = paths.FindSampleFile(Thps2Prototype, "SLUS_900.86");
        Assert.SkipWhen(found is null, "The March 2000 THPS2 PlayStation prototype is unavailable.");
        var executable = found!;
        var bytes = File.ReadAllBytes(executable);

        var names = ThpsPsxLevelCatalog.ReadNames(bytes);

        Assert.Equal(["Marseille", "SkateStreet", "NY City", "School 2", "Philadelphia", "Venice Beach", "The Hangar",
            "The Bullring"], names.Select(name => name.Name));
        Assert.Equal(["skmar.psx", "skss.psx", "skny.psx", "sksl2.psx", "skph.psx", "skven.psx", "skven.psx", "skven.psx"],
            names.Select(name => name.GeometryFile));
        Assert.Empty(ThpsPsxLevelCatalog.Read(bytes));
        Assert.True(ThpsPsxLevelCatalog.TryMatchName(names, "SkVen.psx", out var venice));
        Assert.Equal("Venice Beach", venice.Name);

        // This disc ships Marseille only.
        var marseille = paths.FindSampleFile(Thps2Prototype, "skmar.psx");
        Assert.NotNull(marseille);
        var fromDisc = PsxLevelNameInstall.ReadNames(Path.GetDirectoryName(executable)!,
            TestContext.Current.CancellationToken);
        Assert.True(ThpsPsxLevelCatalog.TryMatchName(fromDisc, Path.GetFileName(marseille), out var level));
        Assert.Equal("Marseille", level.Name);
    }

    /// <summary>Other builds, regions and the game's sequel keep the same row shape at other offsets.</summary>
    [Theory]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", "PSX.EXE", 35, "l8a4_g.psx", "Spidey vs. Doctor Octopus!")]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", "SLUS_013.78", 24, "e2m3_g.psx", "Wind Tunnel")]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "SLES_036.23", 24, "e2m3_g.psx", "Crash Flight!")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE", 8, "skbul.psx", "The Bullring")]
    public void OtherBuildsAreFoundByTheirRowShape(string build, string file, int count, string geometry, string expected)
    {
        var found = paths.FindSampleFile(build, file);
        Assert.SkipWhen(found is null, $"{build} is unavailable.");
        var executable = found!;

        var names = ThpsPsxLevelCatalog.ReadNames(File.ReadAllBytes(executable));

        Assert.Equal(count, names.Count);
        Assert.True(ThpsPsxLevelCatalog.TryMatchName(names, geometry, out var match));
        Assert.Equal(expected, match.Name);
        Assert.NotNull(paths.FindSampleFile(build, geometry));
        Assert.Equal(names, PsxLevelNameInstall.ReadNames(Path.GetDirectoryName(executable)!,
            TestContext.Current.CancellationToken));
    }

    /// <summary>Tables of other shapes, and executables without one, are not misread.</summary>
    [Theory]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73")]
    // Twelve-byte rows of name, trigger and one flag.
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", "PSX.EXE")]
    // Twelve-byte rows of name, city and trigger.
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "PSX.EXE")]
    public void OtherTableShapesGiveNoNames(string build, string file)
    {
        var found = paths.FindSampleFile(build, file);
        Assert.SkipWhen(found is null, $"{build} is unavailable.");
        Assert.Empty(ThpsPsxLevelCatalog.ReadNames(File.ReadAllBytes(found!)));
    }

    /// <summary>The US THPS executables name their parks from the fixed tables, which the row shape finds too.</summary>
    [Theory]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", ThpsPsxLevelCatalog.Thps1ExecutableName, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", ThpsPsxLevelCatalog.Thps2ExecutableName, true)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", ThpsPsxLevelCatalog.Thps3ExecutableName, true)]
    // THPS4 keeps its trigger at +0x10, outside the shared SLevel lead fields.
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", ThpsPsxLevelCatalog.Thps4ExecutableName, false)]
    public void RetailParksKeepTheirFixedTables(string build, string file, bool foundByShape)
    {
        var found = paths.FindSampleFile(build, file);
        Assert.SkipWhen(found is null, $"{build} is unavailable.");
        var bytes = File.ReadAllBytes(found!);
        var parks = ThpsPsxLevelCatalog.Read(bytes);
        Assert.NotEmpty(parks);
        var expected = parks.Select(park => new PsxLevelName(park.Index, park.Name, park.GeometryFile)).ToArray();

        Assert.Equal(expected, ThpsPsxLevelCatalog.ReadNames(bytes));
        var detailed = ThpsPsxLevelCatalog.ReadNames(bytes, includeSkaterDetails: true);
        Assert.Equal(expected, detailed.Select(level => level with { SkaterDetails = null }));
        Assert.All(detailed, level =>
        {
            var detail = Assert.IsType<PsxSkaterLevelDetails>(level.SkaterDetails);
            var park = parks[level.Index];
            Assert.Equal(park.Location, detail.Location);
            Assert.Equal(park.TriggerFile, detail.TriggerFile);
            Assert.Equal(park.MenuArtwork, detail.MenuArtwork);
            Assert.Equal(detail.Competition == true, detail.MedalScores is not null);
            if (!foundByShape)
            {
                Assert.Null(detail.SoundBank);
                Assert.Null(detail.Competition);
                Assert.Null(detail.Locked);
            }
        });
        var byShape = PsxLevelNameTable.Read(ThpsPsxLevelCatalog.Image(bytes));
        if (foundByShape)
        {
            Assert.Equal(expected, byShape);
        }
        else
        {
            Assert.Empty(byShape);
        }
        var expectedMedals = file switch
        {
            ThpsPsxLevelCatalog.Thps1ExecutableName => new PsxMedalScores(15000, 10000, 5000),
            ThpsPsxLevelCatalog.Thps2ExecutableName => new PsxMedalScores(50000, 35000, 20000),
            ThpsPsxLevelCatalog.Thps3ExecutableName => new PsxMedalScores(50000, 35000, 20000),
            _ => null
        };
        Assert.Equal(expectedMedals, detailed.FirstOrDefault(level => level.SkaterDetails?.Competition == true)
            ?.SkaterDetails?.MedalScores);
        if (file == ThpsPsxLevelCatalog.Thps1ExecutableName)
        {
            Assert.Equal(new uint?[] { 0, 2, 5, 8, 0, 13, 18, 0, 26 },
                detailed.Select(level => level.SkaterDetails?.TapesToUnlock));
            Assert.Equal(new uint?[] { 0, 0, 0, 0, 1, 0, 0, 2, 0 },
                detailed.Select(level => level.SkaterDetails?.MedalsToUnlock));
        }
        else
        {
            Assert.All(detailed, level =>
            {
                Assert.Null(level.SkaterDetails?.TapesToUnlock);
                Assert.Null(level.SkaterDetails?.MedalsToUnlock);
            });
        }
    }
}
