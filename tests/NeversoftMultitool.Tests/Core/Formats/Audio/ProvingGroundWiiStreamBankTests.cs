// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class ProvingGroundWiiStreamBankTests(TestPaths paths)
{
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
