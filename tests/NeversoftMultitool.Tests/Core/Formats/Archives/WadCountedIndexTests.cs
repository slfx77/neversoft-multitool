// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>The WADs of Disney's Extreme Skate Adventure for the Xbox whose index counts its entries.</summary>
public sealed class WadCountedIndexTests(TestPaths paths)
{
    private const string Build = "Disney's Extreme Skate Adventure (2003-6-19, Xbox - Final)";
    private static readonly byte[] AsfStart = [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11];

    [Theory]
    [InlineData("music_wma.wad", 37)]
    [InlineData("wma.wad", 1007)]
    public void GetFileList_FindsEverySound(string file, int count)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var wad = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), "data", "streams", "wma", file);
        Assert.SkipWhen(!File.Exists(wad), $"{file} is unavailable.");

        var entries = WadArchive.GetFileList(wad);

        Assert.Equal(count, entries.Count);
        using var stream = File.OpenRead(wad);
        var start = new byte[AsfStart.Length];
        foreach (var entry in entries)
        {
            Assert.InRange(entry.Offset + entry.Size, 1, stream.Length);
            stream.Position = entry.Offset;
            stream.ReadExactly(start);
            Assert.Equal(AsfStart, start);
        }
    }

    [Theory]
    [InlineData(new byte[] { 1, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, true)]
    [InlineData(new byte[] { 2, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, false)]
    [InlineData(new byte[] { 0, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 1 }, false)]
    public void Matches_WantsTheExactNumberOfEntries(byte[] file, bool expected)
    {
        using var stream = new MemoryStream(file);
        Assert.Equal(expected, WadCountedIndex.Matches(stream));
    }
}
