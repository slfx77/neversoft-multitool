using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SeqSynthesizerLoopTests
{
    [Theory]
    [InlineData(36, 1.0, 0)]
    [InlineData(24, 0.5, 0)]
    [InlineData(120, 128.0, 0)]
    [InlineData(36, 1.0, 28)]
    [InlineData(24, 0.5, 28)]
    [InlineData(120, 128.0, 28)]
    public void LoopingVoice_MatchesAuthoredWaveformAcrossExclusiveEndAndMultiplePeriods(
        int note, double step, int loopStart)
    {
        var authored = BuildAuthoredSamples(loopStart);
        var bankBytes = BuildBank(authored, loopStart);
        var songBytes = BuildSong((byte)note);
        var bankOriginal = bankBytes.ToArray();
        var songOriginal = songBytes.ToArray();
        var bank = VabProgramSet.Parse(bankBytes);
        var song = SeqFile.Parse(songBytes, TestContext.Current.CancellationToken);
        Assert.NotNull(bank);
        Assert.NotNull(song);
        var decoded = bank.GetPcm(1, TestContext.Current.CancellationToken);
        Assert.NotNull(decoded);
        Assert.Equal(authored, decoded.Samples);
        Assert.Equal(loopStart, decoded.LoopStart);
        Assert.Equal(authored.Length, decoded.LoopEnd);

        var pcm = SeqSynthesizer.Render(song, bank, TestContext.Current.CancellationToken);

        Assert.NotNull(pcm);
        // This is a full public render, not a sampler helper test. The tone is
        // hard-left with unity gain; its attack reaches full level at frame 2.
        // The note is held for 2,205 frames, so these samples precede release.
        Assert.True(pcm.Length >= 512 * 2);
        for (var frame = 2; frame < 512; frame++)
        {
            var expected = ExpectedSample(authored, frame * step, loopStart);
            Assert.Equal(expected, pcm[frame * 2]);
            Assert.Equal((short)0, pcm[frame * 2 + 1]);
        }

        // The boundary oracle explicitly includes the last original sample,
        // fractional interpolation over the seam, and the first wrapped one.
        if (step.Equals(1d))
        {
            Assert.Equal(authored[^1], pcm[(authored.Length - 1) * 2]);
            Assert.Equal(authored[loopStart], pcm[authored.Length * 2]);
        }

        if (step.Equals(0.5d))
        {
            Assert.Equal((short)((authored[^1] + authored[loopStart]) / 2),
                pcm[(authored.Length * 2 - 1) * 2]);
        }

        Assert.Equal(songOriginal, songBytes);
        Assert.Equal(bankOriginal, bankBytes);
        Assert.Equal(authored, decoded.Samples);
    }

    [Theory]
    [InlineData(36, 1.0)]
    [InlineData(24, 0.5)]
    [InlineData(120, 128.0)]
    public void OneShotVoice_RendersFinalSampleIntervalThenStaysSilent(int note, double step)
    {
        var authored = BuildAuthoredSamples(0);
        var bankBytes = BuildBank(authored, -1);
        var songBytes = BuildSong((byte)note);
        var bankOriginal = bankBytes.ToArray();
        var songOriginal = songBytes.ToArray();
        var bank = VabProgramSet.Parse(bankBytes);
        var song = SeqFile.Parse(songBytes, TestContext.Current.CancellationToken);
        Assert.NotNull(bank);
        Assert.NotNull(song);
        Assert.False(bank.GetPcm(1, TestContext.Current.CancellationToken)!.Loops);

        var pcm = SeqSynthesizer.Render(song, bank, TestContext.Current.CancellationToken);

        Assert.NotNull(pcm);
        for (var frame = 2; frame < 256; frame++)
        {
            var expected = ExpectedSample(authored, frame * step, -1);
            Assert.Equal(expected, pcm[frame * 2]);
            Assert.Equal((short)0, pcm[frame * 2 + 1]);
        }

        if (step.Equals(1d))
        {
            Assert.Equal(authored[^1], pcm[(authored.Length - 1) * 2]);
        }

        if (step.Equals(0.5d))
        {
            Assert.Equal(authored[^1], pcm[(authored.Length * 2 - 1) * 2]);
        }

        var exhaustedFrame = (int)Math.Ceiling(authored.Length / step);
        Assert.All(pcm.Skip(exhaustedFrame * 2), sample => Assert.Equal((short)0, sample));
        Assert.Equal(songOriginal, songBytes);
        Assert.Equal(bankOriginal, bankBytes);
    }

    private static short ExpectedSample(short[] authored, double position, int loopStart)
    {
        if (loopStart < 0 && position >= authored.Length)
        {
            return 0;
        }
        // Independent oracle: sample the unbounded integer timeline, mapping
        // each adjacent integer into the authored intro/period separately.
        // Production instead wraps a fractional cursor before interpolation.
        var integer = (int)Math.Floor(position);

        short At(int time)
        {
            if (time < authored.Length)
            {
                return authored[time];
            }

            if (loopStart < 0)
            {
                return authored[^1];
            }

            var period = authored.Length - loopStart;
            var cycles = (time - loopStart) / period;
            return authored[time - cycles * period];
        }

        var fraction = position - integer;
        return (short)(At(integer) * (1 - fraction) + At(integer + 1) * fraction);
    }

    private static short[] BuildAuthoredSamples(int introSamples)
    {
        var samples = new short[introSamples + 56];
        for (var i = 0; i < samples.Length; i++)
        {
            // Predictor 0, shift 4: each signed nibble becomes nibble * 256.
            // A ramp prevents a wrong-period/intro wrap from matching by chance.
            var nibble = i < introSamples ? 6 : (i - introSamples) % 15 - 7;
            samples[i] = (short)(nibble * 256);
        }

        return samples;
    }

    private static byte[] BuildSong(byte note)
    {
        return
        [
            (byte)'p', (byte)'Q', (byte)'E', (byte)'S', 0, 0, 0, 1,
            0x01, 0xE0, 0x07, 0xA1, 0x20, 4, 2,
            0, 0x90, note, 127,
            48, 0x80, note, 0,
            0, 0xFF, 0x2F, 0
        ];
    }

    private static byte[] BuildBank(short[] authored, int loopStart)
    {
        const int sizeTable = 0xA20;
        var blockCount = authored.Length / 28;
        var bank = new byte[sizeTable + 512 + blockCount * 16];
        BinaryPrimitives.WriteUInt32LittleEndian(bank, 0x56414270);
        BinaryPrimitives.WriteUInt32LittleEndian(bank.AsSpan(4), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(bank.AsSpan(0x12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bank.AsSpan(0x14), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bank.AsSpan(0x16), 1);
        bank[0x20] = 1;
        bank[0x21] = 127;
        bank[0x822] = 127;
        bank[0x823] = 0; // Hard-left, avoiding trigonometric rounding in the oracle.
        bank[0x824] = 36;
        bank[0x827] = 127;
        BinaryPrimitives.WriteUInt16LittleEndian(bank.AsSpan(0x830), 0x000F);
        BinaryPrimitives.WriteUInt16LittleEndian(bank.AsSpan(0x832), 0x0010);
        BinaryPrimitives.WriteInt16LittleEndian(bank.AsSpan(0x836), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bank.AsSpan(sizeTable + 2), (ushort)(blockCount * 2));
        for (var block = 0; block < blockCount; block++)
        {
            var encoded = bank.AsSpan(sizeTable + 512 + block * 16, 16);
            encoded[0] = 4;
            if (loopStart >= 0 && block * 28 == loopStart)
            {
                encoded[1] = SpuAdpcm.FlagLoopStart;
            }

            if (block == blockCount - 1)
            {
                encoded[1] |= (byte)(SpuAdpcm.FlagEnd | (loopStart >= 0 ? SpuAdpcm.FlagLoop : 0));
            }

            for (var pair = 0; pair < 14; pair++)
            {
                var index = block * 28 + pair * 2;
                var low = (authored[index] / 256) & 15;
                var high = (authored[index + 1] / 256) & 15;
                encoded[pair + 2] = (byte)(low | (high << 4));
            }
        }

        return bank;
    }
}