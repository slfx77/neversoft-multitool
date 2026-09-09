using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class ZodiacSoundBankTests(TestPaths paths)
{
    [Fact]
    public void RuntimeWindowPreservesAliasesAndStopsBeforeUnusedStoredBytes()
    {
        var source = Bank();
        var bank = ZodiacSoundBank.Parse(source);
        Assert.Equal(53, bank.Entries.Count);
        Assert.Equal(1, bank.DistinctStreamCount);
        Assert.Equal(3, bank.Entries[0].EncodedBytes);
        Assert.Equal(new short[] { 1, 3, 5, 10, 13, 24 }, KvagAudio.Decode(bank.ReadPlaybackCarrier(0)));
        Assert.Equal(bank.ReadPlaybackCarrier(0), bank.ReadPlaybackCarrier(52));
        Assert.Equal(14, bank.UnplayedTailBytes);
        Assert.Equal(Bank(), source);
        Assert.Throws<ArgumentOutOfRangeException>(() => bank.ReadPlaybackCarrier(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => bank.ReadPlaybackCarrier(53));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    public void RuntimeWindowCanEndExactlyAtEofWithoutUnplayedPadding(int unusedBytes)
    {
        var data = Bank()[..(212 + 17 + unusedBytes)];
        var bank = ZodiacSoundBank.Parse(data);
        Assert.Equal(unusedBytes, bank.UnplayedTailBytes);
        Assert.Equal(new short[] { 1, 3, 5, 10, 13, 24 }, KvagAudio.Decode(bank.ReadPlaybackCarrier(0)));
        Assert.Null(ZodiacSoundBank.Probe(data.AsSpan(..228)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsDecodedAndLvcWrappedBanks(bool compressed)
    {
        var data = Bank();
        if (compressed)
        {
            var encoded = new List<byte>
                { 0x70, (byte)data.Length, (byte)(data.Length >> 8), (byte)(data.Length >> 16) };
            for (var i = 0; i < data.Length; i += 127)
            {
                var count = Math.Min(127, data.Length - i);
                encoded.Add((byte)count);
                encoded.AddRange(data.AsSpan(i, count).ToArray());
            }

            data = encoded.ToArray();
        }

        Assert.Equal(53, ZodiacSoundBank.Parse(data).Entries.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void InvalidDirectoryOrCarrierFailsBeforeWriting(int mutation)
    {
        var data = Bank();
        switch (mutation)
        {
            case 0: data[0] = 0; break;
            case 1: BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), uint.MaxValue); break;
            case 2: BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(216), uint.MaxValue); break;
            case 3: data[224] = 2; break;
        }

        Assert.Null(ZodiacSoundBank.Probe(data));
        using var temp = new MobileAudioTempDirectory();
        File.WriteAllBytes(Path.Combine(temp.Path, "effects_000.wav"), [1, 2, 3]);
        var result = ZodiacSoundBank.ConvertToWav(data, "effects", temp.Path);
        Assert.False(result.Success);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(temp.Path, "effects_000.wav")));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public void AudioCliFindsNamedBankAndExportsEverySlot()
    {
        using var temp = new MobileAudioTempDirectory();
        var input = Path.Combine(temp.Path, "input");
        var output = Path.Combine(temp.Path, "output");
        Directory.CreateDirectory(input);
        var source = Bank();
        File.WriteAllBytes(Path.Combine(input, "sndefx.bin"), source);
        File.WriteAllBytes(Path.Combine(input, "generic.bin"), source);
        Assert.Equal(0, AudioCommand.Execute(input, output, false, 0, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(53, Directory.GetFiles(output, "*.wav").Length);
        Assert.Equal(File.ReadAllBytes(Path.Combine(output, "sndefx_000.wav")),
            File.ReadAllBytes(Path.Combine(output, "sndefx_052.wav")));
        Assert.Equal(source, File.ReadAllBytes(Path.Combine(input, "sndefx.bin")));
    }

    [Fact]
    public void CorpusEveryRuntimeSlotMatchesIndependentWindowPcm()
    {
        var data = ZodiacCorpus.ReadMember(paths, "sndefx.lvc");
        var bank = ZodiacSoundBank.Parse(data);
        Assert.NotNull(paths.GoldenFilesDir);
        using var golden =
            JsonDocument.Parse(File.ReadAllText(Path.Combine(paths.GoldenFilesDir, "ZodiacSoundBank.json")));
        Assert.Equal(golden.RootElement.GetProperty("decodedSha256").GetString(), Hash(data));
        Assert.Equal(53, bank.Entries.Count);
        Assert.Equal(52, bank.DistinctStreamCount);
        Assert.Equal(7855, bank.UnplayedTailBytes);
        foreach (var reference in golden.RootElement.GetProperty("entries").EnumerateArray())
        {
            foreach (var slot in reference.GetProperty("slots").EnumerateArray())
            {
                var index = slot.GetInt32();
                var entry = bank.Entries[index];
                Assert.Equal(reference.GetProperty("offset").GetInt32(), entry.Offset);
                Assert.Equal(reference.GetProperty("runtimeEncodedBytes").GetInt32(), entry.EncodedBytes);
                var pcm = KvagAudio.Decode(bank.ReadPlaybackCarrier(index));
                Assert.Equal(reference.GetProperty("pcmBytes").GetInt32(), pcm.Length * 2);
                Assert.Equal(reference.GetProperty("pcmSha256").GetString(), Hash(MemoryMarshal.AsBytes(pcm.AsSpan())));
            }
        }
    }

    private static byte[] Bank()
    {
        var payload = new byte[17];
        new byte[] { 0x12, 0x34, 0x56 }.CopyTo(payload, 0);
        payload.AsSpan(3).Fill(0x77);
        var carrier = MobileAudioTests.Kvag(payload, 2);
        var data = new byte[212 + carrier.Length];
        for (var i = 0; i < 53; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), 212);
        }

        carrier.CopyTo(data, 212);
        return data;
    }

    private static string Hash(ReadOnlySpan<byte> data)
    {
        return Convert.ToHexStringLower(SHA256.HashData(data));
    }
}