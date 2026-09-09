using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps12AudioCatalogTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllPhysicalDescriptorsAndLogicalBankSelectionsMatchSourceReference(bool sequel)
    {
        var rom = LoadRom(sequel);
        var catalog = GbcThps12AudioCatalog.Load(rom, TestContext.Current.CancellationToken);
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps12Audio.json")));
        var expected = golden.RootElement.GetProperty("titles")[sequel ? 1 : 0];
        Assert.Equal(expected.GetProperty("profile").GetProperty("sha256").GetString(), catalog.RomSha256);
        Assert.Equal(expected.GetProperty("musicBankBytes").GetString(),
            Convert.ToHexStringLower(catalog.ReadBankSelectionTable()));
        Assert.Equal(expected.GetProperty("trailingBytesBeforeNextHelper").GetString(),
            Convert.ToHexStringLower(catalog.ReadUninterpretedBankSelectionTail()));
        Assert.Equal(expected.GetProperty("effectPriorityHex").GetString(),
            Convert.ToHexStringLower(catalog.ReadEffectPriorityTable()));
        Assert.Equal(2, catalog.Banks.Count);
        var descriptors = 0;
        var channels = 0;
        foreach (var bank in catalog.Banks)
        {
            var bankExpected = expected.GetProperty("banks").EnumerateArray()
                .Single(row => row.GetProperty("bank").GetInt32() == bank.Bank);
            Assert.Equal(bankExpected.GetProperty("bankSha256").GetString(), bank.Source.Sha256);
            Assert.Equal(bank.Source.Sha256, Hash(catalog.ReadAudioBank(bank.Bank)));
            Assert.Equal(bankExpected.GetProperty("musicTableHex").GetString(),
                Convert.ToHexStringLower(catalog.ReadMusicPointerTable(bank.Bank)));
            Assert.Equal(expected.GetProperty("sharedEffectsSha256").GetString(), bank.SharedEffectRegion.Sha256);
            Assert.Equal(expected.GetProperty("sharedEffectsBytes").GetInt32(), bank.SharedEffectRegion.Bytes);
            Assert.Equal(expected.GetProperty("sharedDriverAndLookupPrefixBytes").GetInt32(),
                bank.DriverAndLookupPrefix.Bytes);
            foreach (var effect in new[] { false, true })
            {
                var rows = effect ? bank.Effects : bank.Music;
                var references = bankExpected.GetProperty(effect ? "effects" : "music");
                Assert.Equal(references.GetArrayLength(), rows.Count);
                foreach (var row in rows)
                {
                    var reference = references[row.Index];
                    Assert.Equal(reference.GetProperty("sourceOffset").GetInt32(), row.Source.RomOffset);
                    Assert.Equal(reference.GetProperty("address").GetInt32(), row.Source.Address);
                    Assert.Equal(reference.GetProperty("sha256").GetString(), row.Source.Sha256);
                    var raw = effect
                        ? catalog.ReadEffectDescriptor(bank.Bank, row.Index)
                        : catalog.ReadMusicDescriptor(bank.Bank, row.Index);
                    Assert.Equal(reference.GetProperty("sourceHex").GetString(), Convert.ToHexStringLower(raw));
                    Assert.Equal(reference.GetProperty("rateByte").GetByte(), row.RateByte);
                    Assert.Equal(9, row.Source.Bytes);
                    Assert.Equal(2, row.TableEntrySource.Bytes);
                    var referenceChannels = reference.GetProperty("channels");
                    foreach (var channel in row.Channels)
                    {
                        var channelExpected = referenceChannels[channel.Index];
                        Assert.Equal(channelExpected.GetProperty("pointer").GetUInt16(), channel.RawWord);
                        var operation = channelExpected.GetProperty("status").GetString() switch
                        {
                            "stop-channel" => GbcThps12AudioCatalog.ChannelOperation.Stop,
                            "keep-existing-channel" => GbcThps12AudioCatalog.ChannelOperation.KeepExisting,
                            "start-channel-sequence" => GbcThps12AudioCatalog.ChannelOperation.StartSequence,
                            _ => throw new InvalidDataException("Unknown source operation")
                        };
                        Assert.Equal(operation, channel.Operation);
                        var sequence = channelExpected.GetProperty("sourceOffset");
                        Assert.Equal(sequence.ValueKind == JsonValueKind.Null ? null : sequence.GetInt32(),
                            channel.SequenceRomOffset);
                        Assert.Equal(bank.Bank, channel.Bank);
                        Assert.Equal(row.Source.RomOffset + 1 + channel.Index * 2, channel.PointerSource.RomOffset);
                        if (operation == GbcThps12AudioCatalog.ChannelOperation.StartSequence)
                        {
                            Assert.Equal(channel.RawWord, channel.SequenceAddress);
                            Assert.Equal(GbcThps12AudioCatalog.SequenceExtentStatus, channel.ExtentStatus);
                        }
                        else
                        {
                            Assert.Null(channel.SequenceAddress);
                        }

                        channels++;
                    }

                    descriptors++;
                }
            }
        }

        Assert.Equal(sequel ? 94 : 88, descriptors);
        Assert.Equal(descriptors * 4, channels);
        Assert.Equal(15, catalog.MusicSelections.Count);
        foreach (var selection in catalog.MusicSelections)
        {
            var logical = expected.GetProperty("logicalMusic")[selection.Index];
            var row = catalog.ResolveMusic(selection.Index, selection.ConfiguredBank);
            Assert.Equal(logical.GetProperty("selectedBank").GetInt32(), row.Source.Bank);
            Assert.Equal(logical.GetProperty("sourceOffset").GetInt32(), row.Source.RomOffset);
            Assert.Equal(sequel && selection.Index == 0, selection.PreserveCurrentBank);
        }

        Assert.Equal(sequel ? 0xCEF8 : 0xDEF8, catalog.EffectChannelStateAddress);
        Assert.Equal(sequel ? 0xCF7C : 0xDF7C, catalog.MusicChannelStateAddress);
        Assert.Equal(0x21, catalog.ChannelStateStride);
    }

    [Fact]
    public void StopSelectionKeepsExplicitCurrentBankOnlyInSequel()
    {
        var first = GbcThps12AudioCatalog.Load(LoadRom(false), TestContext.Current.CancellationToken);
        var second = GbcThps12AudioCatalog.Load(LoadRom(true), TestContext.Current.CancellationToken);
        Assert.Equal(1, first.ResolveMusic(0, 8).Source.Bank);
        Assert.Throws<InvalidDataException>(() => second.ResolveMusic(0));
        Assert.Equal(1, second.ResolveMusic(0, 1).Source.Bank);
        Assert.Equal(2, second.ResolveMusic(0, 2).Source.Bank);
        Assert.Equal(second.ResolveMusic(0, 1).Source.Sha256, second.ResolveMusic(0, 2).Source.Sha256);
        Assert.All(second.ResolveMusic(0, 2).Channels,
            channel => Assert.Equal(GbcThps12AudioCatalog.ChannelOperation.Stop, channel.Operation));
        Assert.Equal(8, first.ResolveMusic(1).Source.Bank);
        Assert.Equal(1, first.ResolveMusic(14).Source.Bank);
        Assert.Equal(1, second.ResolveMusic(7).Source.Bank);
        Assert.Equal(2, second.ResolveMusic(8).Source.Bank);
    }

    [Fact]
    public void SnapshotAndReturnedBuffersDoNotExposeMutableSource()
    {
        var rom = LoadRom(false);
        var catalog = GbcThps12AudioCatalog.Load(rom, TestContext.Current.CancellationToken);
        var before = Hash(catalog.ReadAudioBank(8));
        Array.Fill(rom, (byte)0);
        Array.Fill(catalog.ReadAudioBank(8), (byte)0);
        Array.Fill(catalog.ReadMusicPointerTable(8), (byte)0);
        Array.Fill(catalog.ReadEffectPointerTable(8), (byte)0);
        Array.Fill(catalog.ReadMusicDescriptor(8, 1), (byte)0);
        Array.Fill(catalog.ReadEffectDescriptor(8, 1), (byte)0);
        Array.Fill(catalog.ReadBankSelectionTable(), (byte)0);
        Array.Fill(catalog.ReadEffectPriorityTable(), (byte)0);
        Array.Fill(catalog.ReadUninterpretedBankSelectionTail(), (byte)0);
        Assert.Equal(before, Hash(catalog.ReadAudioBank(8)));
        Assert.Equal(8, catalog.ResolveMusic(1).Source.Bank);
        Assert.Equal(catalog.SelectorRoutineSource.Sha256, Hash(catalog.ReadSelectorRoutine()));
        Assert.Equal(catalog.EffectRequestRoutineSource.Sha256, Hash(catalog.ReadEffectRequestRoutine()));
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps12AudioCatalog.AudioBank>)catalog.Banks).Clear());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GbcThps12AudioCatalog.Channel>)catalog.ResolveMusic(1).Channels).Clear());
    }

    [Fact]
    public void UnknownCartridgesInvalidIndicesAndCancellationReject()
    {
        Assert.False(GbcThps12AudioCatalog.IsSupported([]));
        Assert.Throws<InvalidDataException>(() => GbcThps12AudioCatalog.Load(new byte[1048576], TestContext.Current.CancellationToken));
        var rom = LoadRom(true);
        var catalog = GbcThps12AudioCatalog.Load(rom, TestContext.Current.CancellationToken);
        Assert.True(GbcThps12AudioCatalog.IsSupported(rom));
        rom[^1] ^= 1;
        Assert.False(GbcThps12AudioCatalog.IsSupported(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps12AudioCatalog.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ResolveMusic(15));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ResolveMusic(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ResolveMusic(0, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadAudioBank(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadEffectDescriptor(1, 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.ReadMusicDescriptor(2, -1));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => GbcThps12AudioCatalog.Load(rom, cancellation.Token));
    }

    private byte[] LoadRom(bool sequel)
    {
        var path = paths.FindSampleFile(
            sequel ? "Tony Hawk's Pro Skater 2 (GBC - Variants)" : "Tony Hawk's Pro Skater (GBC - Variants)",
            "game.gbc");
        Assert.SkipWhen(path == null, "THPS1/2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static string Hash(byte[] value)
    {
        return Convert.ToHexStringLower(SHA256.HashData(value));
    }
}