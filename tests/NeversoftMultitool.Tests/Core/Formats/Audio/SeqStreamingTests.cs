using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Byte-exact streaming regressions against the frozen pre-streaming renderer.
///     Synthetic songs hold notes for milliseconds, followed by the existing
///     two-second release tail. This proves refactor parity, not native PS1 fidelity.
/// </summary>
public sealed class SeqStreamingTests
{
    public static IEnumerable<object[]> BlockCases()
    {
        foreach (var blockFrames in new[] { 1, 27, 28, 55, 56, 127, 8192 })
        {
            foreach (var profile in new[]
                     {
                         "unity-intro-loop", "fractional-two-tones", "high-pitch-multiple-loops",
                         "fractional-one-shot", "tempo-controls-overlap"
                     })
            {
                // Keep one-frame writes bounded to at most two simultaneous
                // voices; overlapping/clipping voices have separate cases.
                if (blockFrames == 1 && profile == "tempo-controls-overlap")
                {
                    continue;
                }

                yield return [profile, blockFrames];
            }
        }
    }

    [Theory]
    [MemberData(nameof(BlockCases))]
    public void RenderAndStreamingWave_MatchFrozenRendererAtEveryBlockBoundary(string profile, int blockFrames)
    {
        var fixture = CreateFixture(profile);
        var expectedPcm = SeqReferenceRenderer.Render(fixture.Seq, fixture.Vab);
        Assert.NotNull(expectedPcm);
        Assert.InRange(expectedPcm.Length / 2, 88_201, 90_000);
        Assert.Contains(expectedPcm, static sample => sample != 0);

        var rendered = SeqSynthesizer.Render(fixture.Seq, fixture.Vab, CancellationToken.None);
        Assert.Equal(expectedPcm, rendered);

        using var wave = new MemoryStream();
        var frameCount = SeqSynthesizer.WriteWave(wave, fixture.Seq, fixture.Vab,
            blockFrames, CancellationToken.None);
        Assert.True(frameCount.HasValue);
        Assert.Equal(expectedPcm.Length / 2, frameCount.Value);
        Assert.Equal(BuildExpectedWave(expectedPcm), wave.ToArray());
        Assert.True(wave.CanWrite); // The caller owns the destination stream.
    }

    [Theory]
    [InlineData(27)]
    [InlineData(127)]
    [InlineData(8192)]
    public void LateClippingPeak_ScalesEarlierBlocksExactlyLikeTheWholeSong(int blockFrames)
    {
        var bank = BuildBank(tones: [new Tone(127, 0, 60, 0, 0x000F, 0x0004)]);
        var events = new List<SeqEvent>
        {
            Event(0, SeqEventType.NoteOn, 60, 8),
            Event(56, SeqEventType.NoteOff, 60, 0)
        };
        // A quiet early voice finishes before eight loud voices begin well
        // after the first 27/127-frame block. Per-block normalization is wrong.
        for (var voice = 0; voice < 8; voice++)
        {
            events.Add(Event(256, SeqEventType.NoteOn, 60, 127));
        }

        events.Add(Event(511, SeqEventType.NoteOff, 60, 0));
        events.Add(Event(600, SeqEventType.EndOfTrack, 0, 0));
        var song = Song([.. events]);
        var earlyOnly = Song(Event(0, SeqEventType.NoteOn, 60, 8),
            Event(56, SeqEventType.NoteOff, 60, 0), Event(600, SeqEventType.EndOfTrack, 0, 0));
        var expected = SeqReferenceRenderer.Render(song, bank)!;
        var unscaledEarly = SeqReferenceRenderer.Render(earlyOnly, bank)!;

        var quietPrefix = Enumerable.Range(0, 55).Select(frame => Math.Abs((int)expected[frame * 2])).Max();
        var unscaledPrefix = Enumerable.Range(0, 55).Select(frame => Math.Abs((int)unscaledEarly[frame * 2])).Max();
        Assert.True(quietPrefix > 0 && quietPrefix * 4 < unscaledPrefix,
            "The fixture must make a later clipping peak attenuate the earlier quiet prefix.");
        Assert.InRange(expected.Max(static sample => Math.Abs((int)sample)), 32_766, 32_767);
        Assert.Equal(expected, SeqSynthesizer.Render(song, bank, cancellationToken: TestContext.Current.CancellationToken));

        using var wave = new MemoryStream();
        Assert.Equal(expected.Length / 2, SeqSynthesizer.WriteWave(wave, song, bank, blockFrames: blockFrames, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(BuildExpectedWave(expected), wave.ToArray());
    }

    [Fact]
    public void RepeatedWritesAndRender_DoNotReuseAdvancedVoiceOrEnvelopeState()
    {
        var fixture = CreateFixture("fractional-two-tones");
        var expected = SeqReferenceRenderer.Render(fixture.Seq, fixture.Vab)!;
        var expectedWave = BuildExpectedWave(expected);
        using var first = new MemoryStream();
        using var second = new MemoryStream();

        SeqSynthesizer.WriteWave(first, fixture.Seq, fixture.Vab, blockFrames: 27, cancellationToken: TestContext.Current.CancellationToken);
        SeqSynthesizer.WriteWave(second, fixture.Seq, fixture.Vab, blockFrames: 8192, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expectedWave, first.ToArray());
        Assert.Equal(expectedWave, second.ToArray());
        Assert.Equal(expected, SeqSynthesizer.Render(fixture.Seq, fixture.Vab, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void EmptyEventList_ReturnsNullWithoutWritingAWaveHeader()
    {
        var song = Song();
        var bank = BuildBank();
        using var stream = new MemoryStream();

        Assert.Null(SeqReferenceRenderer.Render(song, bank));
        Assert.Null(SeqSynthesizer.Render(song, bank, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(SeqSynthesizer.WriteWave(stream, song, bank, blockFrames: 27, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, stream.Length);
        Assert.True(stream.CanWrite);
    }

    private static Fixture CreateFixture(string profile)
    {
        return profile switch
        {
            "unity-intro-loop" => new Fixture(
                Song(Event(0, SeqEventType.ProgramChange, 60, 0),
                    Event(27, SeqEventType.NoteOn, 60, 95),
                    Event(127, SeqEventType.NoteOff, 60, 0),
                    Event(441, SeqEventType.EndOfTrack, 0, 0)),
                BuildBank(programSlot: 60)),
            "fractional-two-tones" => new Fixture(
                Song(Event(0, SeqEventType.Control, 10, 73),
                    Event(0, SeqEventType.PitchBend, 0, 10_001),
                    Event(28, SeqEventType.NoteOn, 61, 87),
                    Event(55, SeqEventType.Control, 7, 8),
                    Event(56, SeqEventType.PitchBend, 0, 0),
                    Event(440, SeqEventType.NoteOff, 61, 0),
                    Event(500, SeqEventType.EndOfTrack, 0, 0)),
                BuildBank(masterVolume: 83, tones:
                    [new Tone(127, 17, 60, 13, 0x800F, 0x0030), new Tone(69, 110, 57, 97, 0x040B, 0x002D)])),
            "high-pitch-multiple-loops" => new Fixture(
                Song(Event(0, SeqEventType.PitchBend, 0, 16_383),
                    Event(55, SeqEventType.NoteOn, 127, 79),
                    Event(127, SeqEventType.NoteOff, 127, 0),
                    Event(441, SeqEventType.EndOfTrack, 0, 0)),
                BuildBank(tones: [new Tone(113, 49, 0, 0, 0x000F, 0x0010)])),
            "fractional-one-shot" => new Fixture(
                Song(Event(55, SeqEventType.NoteOn, 48, 127),
                    Event(300, SeqEventType.NoteOff, 48, 0),
                    Event(441, SeqEventType.EndOfTrack, 0, 0)),
                BuildBank(false, tones: [new Tone(127, 96, 60, 96, 0x000F, 0x0010)])),
            "tempo-controls-overlap" => new Fixture(
                new SeqFile
                {
                    Resolution = 480,
                    InitialTempoMicroseconds = 500_000,
                    TimeSignatureNumerator = 4,
                    TimeSignatureDenominatorPower = 2,
                    Events =
                    [
                        Event(0, SeqEventType.Control, 10, 80), Event(0, SeqEventType.NoteOn, 60, 70),
                        Event(1, SeqEventType.PitchBend, 0, 4096), Event(1, SeqEventType.NoteOn, 67, 100),
                        Event(2, SeqEventType.Control, 7, 46), Event(2, SeqEventType.Control, 11, 97),
                        Event(2, SeqEventType.Control, 10, 0), Event(2, SeqEventType.NoteOn, 48, 95),
                        Event(3, SeqEventType.Tempo, 0, 375_000),
                        Event(3, SeqEventType.Control, 10, 127, 1),
                        Event(3, SeqEventType.NoteOn, 72, 80, 1),
                        Event(4, SeqEventType.NoteOff, 60, 0), Event(5, SeqEventType.NoteOff, 67, 0),
                        Event(6, SeqEventType.EndOfTrack, 0, 0)
                    ]
                }, BuildBank()),
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown bounded fixture.")
        };
    }

    private static SeqFile Song(params SeqEvent[] events)
    {
        return new SeqFile
        {
            Resolution = 44_100,
            InitialTempoMicroseconds = 1_000_000,
            TimeSignatureNumerator = 4,
            TimeSignatureDenominatorPower = 2,
            Events = events
        };
    }

    private static SeqEvent Event(long tick, SeqEventType type, byte data, int value, byte channel = 0)
    {
        return new SeqEvent(tick, type, channel, data, value);
    }

    private static VabProgramSet BuildBank(bool loops = true, byte programSlot = 0, byte masterVolume = 127,
        Tone[]? tones = null)
    {
        var selected = tones is { Length: > 0 } ? tones : [new Tone(127, 64, 60, 0, 0x000F, 0x0010)];
        const int sizeTable = 0x820 + 0x200;
        const int pcmOffset = sizeTable + 512;
        var data = new byte[pcmOffset + 48];
        "pBAV"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 7);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x14), checked((ushort)selected.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x16), 1);
        data[0x20 + programSlot * 16] = checked((byte)selected.Length);
        data[0x21 + programSlot * 16] = masterVolume;
        for (var i = 0; i < selected.Length; i++)
        {
            var tone = selected[i];
            var offset = 0x820 + i * 32;
            data[offset + 2] = tone.Volume;
            data[offset + 3] = tone.Pan;
            data[offset + 4] = tone.Centre;
            data[offset + 5] = tone.Shift;
            data[offset + 7] = 127;
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 16), tone.Adsr1);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset + 18), tone.Adsr2);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 22), 1);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(sizeTable + 2), 6);
        // A distinct 28-sample intro followed by a 56-sample loop. At high
        // pitch a single step crosses many complete loop periods; fractional
        // pitch also interpolates the final sample back to the loop start.
        data.AsSpan(pcmOffset + 2, 14).Fill(0x22);
        data[pcmOffset + 17] = loops ? SpuAdpcm.FlagLoopStart : (byte)0;
        data.AsSpan(pcmOffset + 18, 14).Fill(0x77);
        data[pcmOffset + 33] = loops ? (byte)(SpuAdpcm.FlagEnd | SpuAdpcm.FlagLoop) : SpuAdpcm.FlagEnd;
        data.AsSpan(pcmOffset + 34, 14).Fill(0x99);
        var bank = VabProgramSet.Parse(data);
        Assert.NotNull(bank);
        var pcm = bank.GetPcm(1);
        Assert.NotNull(pcm);
        Assert.Equal(84, pcm.Samples.Length);
        Assert.Equal(loops ? 28 : -1, pcm.LoopStart);
        Assert.Equal(loops ? 84 : -1, pcm.LoopEnd);
        return bank;
    }

    private static byte[] BuildExpectedWave(short[] pcm)
    {
        // Serialize every byte independently of WriteWave and WavWriter, so
        // a header bug or channel/rate/length mismatch cannot share its oracle.
        var payloadLength = checked(pcm.Length * 2);
        var wave = new byte[checked(44 + payloadLength)];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), checked((uint)(36 + payloadLength)));
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(22), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), 44_100);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(28), 176_400);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(32), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(34), 16);
        "data"u8.CopyTo(wave.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(40), checked((uint)payloadLength));
        for (var i = 0; i < pcm.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(44 + i * 2), pcm[i]);
        }

        return wave;
    }

    private sealed record Fixture(SeqFile Seq, VabProgramSet Vab);

    private readonly record struct Tone(byte Volume, byte Pan, byte Centre, byte Shift, ushort Adsr1, ushort Adsr2);
}