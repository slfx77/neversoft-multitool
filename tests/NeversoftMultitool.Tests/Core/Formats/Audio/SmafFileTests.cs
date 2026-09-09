using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using static NeversoftMultitool.Tests.Core.Formats.Audio.SmafFixture;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SmafFileTests
{
    private static readonly int[] ExpectedChannelMasks = [15, 1, 1, 1, 1, 15, 15, 15, 15, 63, 3, 3, 3, 1, 7];

    [Fact]
    public void VariableDurationsAndOriginalOffsetsSurviveParsing()
    {
        var raw = Score(Track(1, Sequence(Control(0, 0), Note(delta: 128, gate: 129), Nop(129))));
        var file = SmafFile.Parse(raw, TestContext.Current.CancellationToken);
        var events = file.Tracks[0].Events;
        Assert.Equal([0, 512, 1028, 1028], events.Select(e => e.Milliseconds));
        Assert.Equal(129, events[1].Gate);
        Assert.Equal("8000018001", events[1].SourceHex);
        foreach (var e in events)
        {
            Assert.Equal(e.SourceHex, Convert.ToHexStringLower(raw.AsSpan(e.Offset, e.SourceHex.Length / 2)));
        }

        Assert.Equal(raw.Length, file.ByteCount);
    }

    [Fact]
    public void EveryOperatorBitAndRawHeaderArePreserved()
    {
        var voice = Convert.FromHexString("43030FFF80F901FFFFFFFFFFFFFFFFFFFFF7");
        var file = SmafFile.Parse(Score(Track(1, Sequence(Nop()), [voice])), TestContext.Current.CancellationToken);
        var v = Assert.Single(file.Voices);
        Assert.Equal((15, 255, 0, 128, 3, 7, 1, 1),
            (v.AuthoredVoiceId, v.Bank, v.Program, v.RawProgram, v.Lfo, v.Feedback, v.Algorithm, v.BasicOctave));
        Assert.Equal(Convert.ToHexStringLower(voice), v.SourceHex);
        foreach (var op in v.Operators)
        {
            Assert.Equal(ExpectedChannelMasks,
                new[]
                {
                    op.Multiplier, op.Vibrato, op.EnvelopeType, op.Sustain, op.KeyScaleRate, op.ReleaseRate,
                    op.DecayRate, op.AttackRate, op.SustainLevel, op.TotalLevel, op.KeyScaleLevel, op.VibratoDepth,
                    op.AmplitudeDepth, op.AmplitudeModulation, op.Waveform
                });
        }
    }

    [Fact]
    public void SetupBindingsFollowTrackNumberRatherThanPhysicalChunkOrder()
    {
        var second = Voice;
        second[4] = 1;
        var file = SmafFile.Parse(Score(Track(2, Sequence(Nop()), [second]), Track(1, Sequence(Nop()))), TestContext.Current.CancellationToken);
        Assert.Equal([1, 2], file.Tracks.Select(t => t.Number));
        Assert.Equal([1, 2], file.Voices.Select(v => v.Track));
        Assert.Equal([0, 1], file.Voices.Select(v => v.Index));
    }

    [Fact]
    public void BadChecksumAndUnsignedContainerLengthAreRejected()
    {
        var raw = Score(Track(1, Sequence(Nop())));
        var corrupt = raw.ToArray();
        corrupt[20] ^= 1;
        Assert.Throws<InvalidDataException>(() => SmafFile.Parse(corrupt, TestContext.Current.CancellationToken));
        BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(12), uint.MaxValue);
        Rechecksum(raw);
        Assert.Throws<InvalidDataException>(() => SmafFile.Parse(raw, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("000000")]
    [InlineData("8080010100000000")]
    [InlineData("00010000000000")]
    [InlineData("000031800000340000000000")]
    [InlineData("00001000000000")]
    [InlineData("00002000000000")]
    [InlineData("00FFF006430390C040F700000000")]
    [InlineData("00FFF005430390C0F700000000")]
    public void TruncatedReservedOrUnsupportedSequenceEncodingsFail(string sequenceHex)
    {
        // All fixtures have valid container sizes/CRC, so rejection must come from the sequence grammar.
        Assert.Throws<InvalidDataException>(() => SmafFile.Parse(Score(Track(1, Convert.FromHexString(sequenceHex))), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void UnsupportedProfilePartialSeekAndDuplicateBindingsFail()
    {
        var sequence = Sequence(Nop());
        Assert.Throws<InvalidDataException>(() =>
            SmafFile.Parse(Score(Track(1, sequence, header: [0, 0, 1, 2, 0, 0])), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => SmafFile.Parse(Score(Track(1, sequence, stop: 0)), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => SmafFile.Parse(Score(Track(1, sequence, [Voice, Voice])), TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => SmafFile.Parse(Score(Track(1, sequence), Track(1, sequence)), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void CancellationPrecedesParsing()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => SmafFile.Parse([], cancel.Token));
    }
}