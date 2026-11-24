// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps1PsxLevelCommandTests(TestPaths paths)
{
    private const string Install = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";

    [CorpusFact]
    public async Task ListsNamedParksFromTheInstallFolderWithoutExporting()
    {
        var exe = paths.FindSampleFile(Install, Thps1PsxLevelCatalog.ExecutableName);
        Assert.SkipWhen(exe is null, "The US THPS1 PlayStation install is unavailable.");
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "level", Path.GetDirectoryName(exe)!]);
        Assert.Empty(parsed.Errors);
        var exit = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);
        Assert.Equal(0, exit);
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(9, lines.Length);
        Assert.StartsWith("Warehouse\t", lines[0]);
        Assert.EndsWith("\tskware.psx", lines[0]);
        Assert.StartsWith("Roswell\t", lines[^1]);
    }

    [CorpusFact]
    public void AllNineMenuPicturesAreTheSameFromDiscAndLooseFiles()
    {
        var exe = paths.FindSampleFile(Install, Thps1PsxLevelCatalog.ExecutableName);
        Assert.SkipWhen(exe is null, "The US THPS1 PlayStation install is unavailable.");
        var directory = Path.GetDirectoryName(exe)!;
        var token = TestContext.Current.CancellationToken;
        var disc = ArchiveAssetBackend.TryOpen(Path.Combine(directory, Thps1PsxLevelInstall.DiscName));
        Assert.NotNull(disc);
        using var owner = disc.FileSystem;
        var levels = Thps1PsxLevelInstall.ReadCatalog(exe, token);
        Assert.Equal(9, levels.Count);
        foreach (var park in levels)
        {
            var archive = Thps1PsxLevelInstall.FindDiscMember(disc, park.MenuArtwork);
            Assert.NotNull(archive);
            var loose = FileSystemAssetSource.FindRelativeFile(directory, "CD/" + park.MenuArtwork);
            Assert.NotNull(loose);
            var photo = Thps1PsxLevelArtwork.Read(archive, 128, token);
            var extracted = Thps1PsxLevelArtwork.Read(new FileSystemAssetSource(loose), 128, token);
            Assert.Equal((128, 46), (photo.Width, photo.Height));
            Assert.True(photo.Pixels.Span.SequenceEqual(extracted.Pixels.Span));
        }
    }
}
