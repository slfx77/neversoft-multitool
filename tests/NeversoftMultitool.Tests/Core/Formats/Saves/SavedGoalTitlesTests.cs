// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Saves;

/// <summary>The goals the games' own scripts add.</summary>
public sealed class SavedGoalTitlesTests(TestPaths paths)
{
    /// <summary>The scripts of each game give the names, titles and levels its saves need.</summary>
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)", "SKATE4", 206, "lon_goal_gaps3", "Skitch the Police Bike", "London", null)]
    [InlineData("Tony Hawk's Underground (2003-10-2, PS2 - Final)", "SKATE5", 238, "vc_goal_gaps2", "Bust Some Flatland", "Vancouver", "Score")]
    [InlineData("Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)", "DATAP", 332, "au_goal_gaps3", "Find the Special Guest", "Australia", "Score")]
    [InlineData("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "DATAP", 440, "z_oi_goal_gaps13", "Take the Lift!", "Oil Rig", "Score")]
    public void EveryGamesScriptsNameItsGoals(string build, string folder, int goals, string name, string title, string level,
        string? record)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Sample builds not available");
        var game = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), folder);
        Assert.SkipUnless(Directory.Exists(game), "The disc is unavailable");

        var titles = SavedGoalTitles.Read(game, TestContext.Current.CancellationToken);

        var key = QbChecksum.HashLower(name);
        Assert.Equal(goals, titles.Count);
        Assert.Equal((name, title, level, record), (titles.Name(key), titles.Title(key), titles.Level(key), titles.Record(key)?.ToString()));
    }

    /// <summary>Every name in the list of names found in saves has the checksum it is listed with.</summary>
    [Fact]
    public void TheNamesFoundInSavesAreProven()
    {
        using var stream = typeof(QbChecksum).Assembly.GetManifestResourceStream("QbKeyNames.SavedNames.txt");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        // A Windows checkout may store the list with CRLF; the loader reads it line by line, as here.
        var lines = reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(305, lines.Length);
        Assert.All(lines, line =>
        {
            var name = line[..line.IndexOf('=', StringComparison.Ordinal)];
            Assert.Equal($"{name}=0x{QbChecksum.HashLower(name):X8}", line);
            Assert.Equal(name, QbChecksum.TryResolve(QbChecksum.HashLower(name)));
        });
    }
}
