// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThpsPsxLevelCommandTests(TestPaths paths)
{
    private const string Thps1 = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
    private const string Thps3 = "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)";
    private const string Thps4 = "Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)";

    [CorpusTheory]
    [InlineData(Thps1, ThpsPsxLevelCatalog.Thps1ExecutableName, 9, "Warehouse", "skware.psx", "Roswell")]
    [InlineData(Thps2, ThpsPsxLevelCatalog.Thps2ExecutableName, 10, "The Hangar", "skhan.psx", "Skate Heaven")]
    [InlineData(Thps3, ThpsPsxLevelCatalog.Thps3ExecutableName, 9, "Foundry", "aafoun.psx", "Downhill")]
    [InlineData(Thps4, ThpsPsxLevelCatalog.Thps4ExecutableName, 8, "California College", "a1col_g.psx", "Little Big World")]
    public async Task ListsNamedParksFromTheInstallFolderWithoutExporting(string build, string executable,
        int count, string first, string scene, string last)
    {
        var exe = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(exe is null, "The US PlayStation install is unavailable.");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", Path.GetDirectoryName(exe)!]);
        Assert.Empty(parsed.Errors);
        var exit = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);
        Assert.Equal(0, exit);
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(count, lines.Length);
        Assert.StartsWith(first + "\t", lines[0]);
        Assert.EndsWith("\t" + scene, lines[0]);
        Assert.StartsWith(last + "\t", lines[^1]);
    }

    [CorpusTheory]
    [InlineData(Thps1, ThpsPsxLevelCatalog.Thps1ExecutableName, 9, 46)]
    [InlineData(Thps2, ThpsPsxLevelCatalog.Thps2ExecutableName, 10, 31)]
    [InlineData(Thps3, ThpsPsxLevelCatalog.Thps3ExecutableName, 9, 31)]
    [InlineData(Thps4, ThpsPsxLevelCatalog.Thps4ExecutableName, 8, 123)]
    public void MenuPicturesAreTheSameFromDiscAndLooseFiles(string build, string executable, int count, int height)
    {
        var exe = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(exe is null, "The US PlayStation install is unavailable.");
        var directory = Path.GetDirectoryName(exe)!;
        var token = TestContext.Current.CancellationToken;
        var disc = ArchiveAssetBackend.TryOpen(Path.Combine(directory, ThpsPsxLevelInstall.DiscName));
        Assert.NotNull(disc);
        using var owner = disc.FileSystem;
        var levels = ThpsPsxLevelInstall.ReadCatalog(exe, token);
        Assert.Equal(count, levels.Count);
        foreach (var park in levels)
        {
            var archive = ThpsPsxLevelInstall.FindDiscMember(disc, park.MenuArtwork);
            Assert.NotNull(archive);
            var loose = ThpsPsxLevelInstall.FindLooseMenuArtwork(Path.Combine(directory, "CD"), park);
            Assert.NotNull(loose);
            var photo = ThpsPsxLevelArtwork.Read(archive, 128, token);
            var extracted = ThpsPsxLevelArtwork.Read(new FileSystemAssetSource(loose), 128, token);
            Assert.Equal((128, height), (photo.Width, photo.Height));
            Assert.True(photo.Pixels.Span.SequenceEqual(extracted.Pixels.Span));
        }
    }
}
