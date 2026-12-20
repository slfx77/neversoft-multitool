// SPDX-License-Identifier: 0BSD

using System.Runtime.CompilerServices;
using System.Text;
using NeversoftMultitool.Core.Formats.GameData;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Tests.Core.Formats.GameData;

public sealed class PsxGameRecordSourceTests(TestPaths paths)
{
    [Fact]
    public async Task ReadsExactArchiveOccurrencesAndSkipsUnrelatedPayloads()
    {
        await using var archive = new RecordAssetSource();
        var files = await PsxGameRecordSource.ReadAsync(archive, TestContext.Current.CancellationToken);

        Assert.Equal(["Doctor Octopus", "Black Cat"], files.Select(file => Assert.Single(file.Bios).Fields[0].Lines[0]));
        Assert.Null(PsxGameRecordSource.SingleGameTitleKey(files));
        Assert.All(files, file => Assert.Equal("disc/CD/CHARBIO.DAT", file.Path));
        Assert.Equal(["0", "1"], archive.Opened.Select(reference => reference.OccurrenceId));
    }

    [Fact]
    public async Task RetailThps2PublishesGoalsRosterTricksAndSameFolderPresets()
    {
        const string build = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
        var executable = paths.FindSampleFile(build, "SLUS_010.66");
        Assert.SkipWhen(executable is null, $"{build} is unavailable.");
        await using var source = new FolderAssetSource(Path.GetDirectoryName(executable!)!);
        var assets = new List<AssetReference>();
        var files = await PsxGameRecordSource.ReadAsync(source, TestContext.Current.CancellationToken, assets);
        var links = new PsxRecordAssetLinks(assets, source.PathComparer);

        var main = Assert.Single(files, static file => file.Path == "SLUS_010.66");
        Assert.Equal("GameData.Title.Thps2", PsxGameRecordSource.SingleGameTitleKey(files));
        Assert.Equal(10, main.Levels.Count);
        Assert.Equal("CD/skhan.psx", links.Resolve(main.Path, main.Levels[0].GeometryFile)?.Path,
            ignoreCase: true);
        var hangar = Assert.IsType<PsxSkaterLevelDetails>(main.Levels[0].SkaterDetails);
        Assert.Equal("Mullet Falls MT", hangar.Location);
        Assert.Equal("skhan_t.trg", hangar.TriggerFile);
        Assert.Equal("hangar", hangar.SoundBank);
        Assert.False(hangar.Competition);
        Assert.False(hangar.Locked);
        Assert.True(main.Levels[2].SkaterDetails?.Competition);
        Assert.Equal("Barrel Hunt", main.Goals[main.Levels[0].Index][4].Text);
        Assert.Equal("Tony Hawk", main.Skaters[0].Name);
        Assert.Equal(20, main.Skaters.Count);
        Assert.Equal("End Game", main.GameText[158]);
        Assert.Equal(new ThpsPsxGap(393, 2706, 100, "[CHOPPER HOP]", "AIR GAPS"),
            Assert.Single(main.Gaps, static gap => gap.Id == 2706));
        var tricks = Assert.Single(files, static file => file.Path == "CD/tricks.bin").Tricks;
        Assert.Contains((ushort)100, Assert.Single(tricks, trick => trick.Name == "Kickflip").PointValues);
        Assert.Contains((ushort)500, Assert.Single(tricks, trick => trick.Name == "360 Flip").PointValues);
        Assert.NotNull(Assert.Single(files, static file => file.Path == "CD/cretex.bin").CreateParts);
        Assert.Equal(24, Assert.Single(files, static file => file.Path == "CD/creedit.bin").Premades.Count);
    }

    [Fact]
    public void RecordAssetLinksStayInTheOwningDiscAndRejectAmbiguousOccurrences()
    {
        var fixture = new AssetReference("source", "disc/CD/skhan.psx", "1");
        var sameNameOnOtherDisc = new AssetReference("source", "other/CD/skhan.psx", "2");
        var secondOccurrence = new AssetReference("source", "disc/CD/skhan.psx", "3");
        var index = new PsxRecordAssetLinks([fixture, sameNameOnOtherDisc], StringComparer.OrdinalIgnoreCase);
        Assert.Equal(fixture, index.Resolve("disc/SLUS_010.66", "SKHAN.PSX"));
        Assert.Equal(sameNameOnOtherDisc, index.Resolve("other/SLUS_010.66", "CD/skhan.psx"));
        Assert.Null(index.Resolve("unknown/SLUS_010.66", "skhan.psx"));
        Assert.Null(new PsxRecordAssetLinks([fixture, secondOccurrence], StringComparer.OrdinalIgnoreCase)
            .Resolve("disc/SLUS_010.66", "CD/skhan.psx"));
    }

    [Theory]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", "skware.psx", "GameData.Title.Thps1")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", "skhan.psx", "GameData.Title.Thps2")]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", "aafoun.psx", "GameData.Title.Thps3")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", "a1col_g.psx", "GameData.Title.Thps4")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", "items.psx", null)]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73", "wh_1.psx", null)]
    public async Task LooseLevelTitleRequiresAnAuthoredGeometryMatch(string build, string executableName,
        string geometry, string? expectedTitle)
    {
        var executable = paths.FindSampleFile(build, executableName);
        Assert.SkipWhen(executable is null, $"{build} is unavailable.");
        var levelPath = Path.Combine(Path.GetDirectoryName(executable!)!, "CD", geometry);
        Assert.SkipWhen(!File.Exists(levelPath), $"The original {geometry} is unavailable.");

        var title = await PsxGameRecordSource.TryReadGameTitleForLooseLevelAsync(levelPath, TestContext.Current.CancellationToken);

        Assert.Equal(expectedTitle, title);
    }

    [Fact]
    public async Task LooseLevelWithCompetingBootFilesHasNoGameTitle()
    {
        const string build = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
        var executable = paths.FindSampleFile(build, "SLUS_010.66");
        Assert.SkipWhen(executable is null, $"{build} is unavailable.");
        var originalLevel = Path.Combine(Path.GetDirectoryName(executable!)!, "CD", "skhan.psx");
        Assert.SkipWhen(!File.Exists(originalLevel), "The original Hangar geometry is unavailable.");
        var folder = Directory.CreateTempSubdirectory("nmt-loose-psx-");
        try
        {
            var cd = folder.CreateSubdirectory("CD").FullName;
            var level = Path.Combine(cd, "skhan.psx");
            File.Copy(originalLevel, level);
            File.Copy(executable!, Path.Combine(cd, "SLUS_010.66"));
            File.Copy(executable!, Path.Combine(cd, "PSX.EXE"));
            File.Copy(executable!, Path.Combine(folder.FullName, "SLUS_010.66"));

            Assert.Null(await PsxGameRecordSource.TryReadGameTitleForLooseLevelAsync(level,
                TestContext.Current.CancellationToken));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void AuthoredLinkCaseDoesNotChangeTheOwningSourceDirectory()
    {
        var fixture = new AssetReference("source", "disc/CD/hawk2_l.psx");
        var otherDisc = new AssetReference("source", "Disc/CD/hawk2_l.psx");
        var index = new PsxRecordAssetLinks([fixture, otherDisc], StringComparer.Ordinal);

        Assert.Equal(fixture, index.Resolve("disc/SLUS_010.66", "HAWK2_L.PSX"));
        Assert.Equal(fixture, index.Resolve("disc/SLUS_010.66", "cd\\HAWK2_L.PSX"));
        Assert.Equal(otherDisc, index.Resolve("Disc/SLUS_010.66", "HAWK2_L.PSX"));
        Assert.Null(index.Resolve("DISC/SLUS_010.66", "HAWK2_L.PSX"));

        var caseVariant = new AssetReference("source", "disc/CD/HAWK2_L.PSX");
        var ambiguous = new PsxRecordAssetLinks([fixture, caseVariant], StringComparer.Ordinal);
        Assert.Null(ambiguous.Resolve("disc/SLUS_010.66", "CD/HAWK2_L.PSX"));
    }

    [Fact]
    public async Task RetailThps3DistinguishesMovieDeclarationsFromFilesPresentInTheSource()
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";
        var executable = paths.FindSampleFile(build, "SLUS_014.19");
        Assert.SkipWhen(executable is null, $"{build} is unavailable.");
        await using var source = new FolderAssetSource(Path.GetDirectoryName(executable!)!);
        var files = await PsxGameRecordSource.ReadAsync(source, TestContext.Current.CancellationToken);
        Assert.Equal("GameData.Title.Thps3", PsxGameRecordSource.SingleGameTitleKey(files));
        var movies = Assert.Single(files, file => file.Path == "SLUS_014.19").Movies;

        Assert.Equal(31, movies.Count);
        Assert.Equal(19, movies.Count(movie => movie.PresentInSource));
        Assert.Equal(new Thps3PsxMovie(3, "INTRO.STR", "Intro", 320, 240, 1534) { PresentInSource = true }, movies[3]);
        Assert.Equal(new Thps3PsxMovie(5, "HANGAR.STR", null, 176, 48, 450), movies[5]);
        Assert.Equal(new Thps3PsxMovie(17, "X/HAWK.STR", "Tony Hawk", 320, 240, 762) { PresentInSource = true }, movies[17]);
    }

    [Theory]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", 157, 1, 0, 3)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", 478, 158, 1, 19)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", 511, 162, 1, 18)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", 517, 155, 3, 24)]
    public async Task RetailTextKeepsOriginalSlotsIncludingBlankAndRepeatedText(string build, string filename,
        int count, int endGameIndex, int blankCount, int repeatedCount)
    {
        var executable = paths.FindSampleFile(build, filename);
        Assert.SkipWhen(executable is null, $"{build} is unavailable.");
        var bytes = await File.ReadAllBytesAsync(executable!, TestContext.Current.CancellationToken);

        var text = ThpsPsxGameText.Read(bytes);

        Assert.Equal(count, text.Count);
        Assert.Equal("End Game", text[endGameIndex]);
        Assert.Equal(blankCount, text.Count(string.IsNullOrWhiteSpace));
        Assert.Equal(repeatedCount, text.Count - text.Distinct(StringComparer.Ordinal).Count());
        Assert.Empty(ThpsPsxGameText.Read(bytes.AsSpan(0, bytes.Length / 2)));
    }

    [Theory]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", 165, 97, 3318, 250, "[FOUNTAIN GAP", null)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", 367, 393, 2706, 100, "[CHOPPER HOP]", "AIR GAPS")]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", 237, 27, 1075, 500, "[Get Up There!]", "Wall Grind Gaps")]
    public async Task RetailGapTablesKeepAuthoredScoresNamesAndCategories(string build, string filename,
        int count, int slot, int id, int points, string name, string? category)
    {
        var executable = paths.FindSampleFile(build, filename);
        Assert.SkipWhen(executable is null, $"{build} is unavailable.");
        var bytes = await File.ReadAllBytesAsync(executable!, TestContext.Current.CancellationToken);

        var gaps = ThpsPsxGapTable.Read(bytes);

        Assert.Equal(count, gaps.Count);
        Assert.Equal(new ThpsPsxGap(slot, id, points, name, category), Assert.Single(gaps, gap => gap.Id == id));
        Assert.Empty(ThpsPsxGapTable.Read(bytes.AsSpan(0, bytes.Length / 2)));
    }

    [Fact]
    public async Task RetailThps4ReadsGapOverlayOnceAndRetainsTheSourcePath()
    {
        const string build = "Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)";
        var executable = paths.FindSampleFile(build, "SLUS_014.85");
        Assert.SkipWhen(executable is null, $"{build} is unavailable.");
        var directory = Path.GetDirectoryName(executable!)!;
        var token = TestContext.Current.CancellationToken;
        await using var source = new FolderAssetSource(directory);
        var files = await PsxGameRecordSource.ReadAsync(source, token);

        var record = Assert.Single(files, static file => file.Gaps.Count > 0);
        Assert.Equal("CD/levelsel.bin", record.Path);
        Assert.Equal(285, record.Gaps.Count);
        Assert.Equal(new ThpsPsxGap(1, 1104, 250, "[OVER THE TRENCH]", "AIR GAPS"), record.Gaps[0]);
        Assert.Equal(new ThpsPsxGap(322, 802, 1, "[OVERBOOTHS GOAL 1]", "OTHER GAPS"), record.Gaps[^1]);

        var bytes = await File.ReadAllBytesAsync(Path.Combine(directory, "CD", "levelsel.bin"), token);
        Assert.Empty(Thps4PsxGapOverlay.Read(bytes.AsSpan(0, bytes.Length / 2)));
        bytes[0x760] = 0;
        Assert.Empty(Thps4PsxGapOverlay.Read(bytes));
    }

    private sealed class RecordAssetSource : IAssetSource
    {
        public string Id => "records-fixture";
        public string DisplayName => "Records fixture";
        public StringComparer PathComparer => StringComparer.OrdinalIgnoreCase;
        internal List<AssetReference> Opened { get; } = [];

        public async IAsyncEnumerable<AssetEntry> EnumerateAsync(string? prefix = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new AssetEntry(new AssetReference(Id, "other.bin", "other"), 40);
            yield return new AssetEntry(new AssetReference(Id, "elsewhere/charbio.dat", "too-large"), 64 * 1024 * 1024);
            yield return new AssetEntry(new AssetReference(Id, "disc/CD/CHARBIO.DAT", "0"), null);
            yield return new AssetEntry(new AssetReference(Id, "disc/CD/CHARBIO.DAT", "1"), null);
            await Task.CompletedTask;
        }

        public ValueTask<Stream> OpenReadAsync(AssetReference reference, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Opened.Add(reference);
            var name = reference.OccurrenceId == "0" ? "Doctor Octopus" : "Black Cat";
            var sheet = $"\u0001spidey\0\u0002ii\0Name:\0\u0002DDd{name}\0";
            byte[] input = [.. Encoding.ASCII.GetBytes(sheet), 0xFF];
            return ValueTask.FromResult<Stream>(new MemoryStream(input));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
