// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class ProvingGroundWiiStreamBankTests(TestPaths paths)
{
    [Fact]
    public async Task OpeningRetailWadOffersThePairedStereoBankAndArchiveContents()
    {
        var folder = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)",
            "streams");
        var index = Path.Combine(folder, "streamsnef.hdp");
        var wad = Path.Combine(folder, "streamsn.wad");
        Assert.SkipWhen(!File.Exists(index) || !File.Exists(wad), "Original Proving Ground Wii streams unavailable.");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(wad), token);
        var classifier = new BrowseClassifier([FilesAudioFiles.NameRule]);
        await using var tree = await BrowseTree.LoadArchiveAsync(session.Current!, classifier, token);

        var node = Assert.Single(tree.Root.Children, child => child.Name == "streamsn.wad");
        Assert.True(FilesAudioFiles.IsAudioFile(node));
        Assert.False(node.HasArchiveName);
        Assert.Contains(tree.Root.Children, child => child.Origin is ArchiveEntryOrigin || child.IsFolder);
        var source = Assert.IsType<FileSystemAssetSource>(BrowseAssetSources.Create(node, tree));
        var chosenIndex = ProvingGroundWiiStreamBank.FindDefaultIndex(source.FileSystemPath!, token);
        Assert.Equal(index, chosenIndex, ignoreCase: true);
        var direct = ProvingGroundWiiStreamBank.Open(chosenIndex!, token);
        var openedIndex = ProvingGroundWiiStreamBank.Open(index, token);
        Assert.NotEmpty(direct.Pairs);
        Assert.Equal(openedIndex.Pairs, direct.Pairs);
    }

    /// <summary>
    ///     The bank holds no handle between reads: listing a cue reads its channels and closes them, and a channel's
    ///     stream owns the WAD it opened, and only that.
    /// </summary>
    [Fact]
    public void BankHoldsItsWadOnlyWhileAChannelIsRead()
    {
        var folder = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (2007-10-16, Wii - Final)",
            "streams");
        var index = Path.Combine(folder, "streamsnef.hdp");
        var wad = Path.Combine(folder, "streamsn.wad");
        Assert.SkipWhen(!File.Exists(index) || !File.Exists(wad), "Original Proving Ground Wii streams unavailable.");
        var token = TestContext.Current.CancellationToken;
        var bank = ProvingGroundWiiStreamBank.Open(index, token);
        var pair = bank.Pairs.First();
        var cue = bank.CreateCue(pair, token);
        Assert.True(cue.SampleRate > 0);
        File.Open(wad, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();

        using (var channel = bank.OpenChannel(pair.Master))
        {
            Assert.Throws<IOException>(() => File.Open(wad, FileMode.Open, FileAccess.Read, FileShare.None).Dispose());
            Assert.NotEqual(-1, channel.ReadByte());
        }

        File.Open(wad, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
    }
}
