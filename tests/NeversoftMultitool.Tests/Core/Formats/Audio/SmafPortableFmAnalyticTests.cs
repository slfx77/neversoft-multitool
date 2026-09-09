using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using static NeversoftMultitool.Tests.Core.Formats.Audio.SmafFixture;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class SmafPortableFmAnalyticTests
{
    [Theory]
    [InlineData(0, 127, "84be64bed9117bc0c43a9bb88cee21686dec04605c111e222f8d48db2da26283")]
    [InlineData(127, 127, "7660da400c1888860c84e38377ee15e47c6fec8be2c717fe6bf3517ffeccdaca")]
    [InlineData(0, 0, "ffb2945d5422f3dc712e7e55f2843ea590ab16a73c4983be6314c5ee712f255b")]
    public void ZeroFrequencySquareHasAnalyticAttackReleaseAndPanEndpoints(int pan, int volume, string expectedHash)
    {
        // Independent C reference analytic-left/right/zero: DC carrier, silent phase-zero
        // modulator, 91-sample linear attack, held to sample192, 1448-sample release.
        var file = SmafFile.Parse(Score(Track(1, Sequence(Control(0, 0), Control(7, volume), Control(10, pan),
            Direct(12, 32), Direct(11, 0), Direct(12, 0, 1), Nop()))), TestContext.Current.CancellationToken);
        using var pcm = new MemoryStream();
        var result = SmafPortableFmRenderer.Render(file, pcm, token: TestContext.Current.CancellationToken);
        var data = pcm.ToArray();
        Assert.Equal(1640, result.Frames);
        Assert.Equal(1256, result.ReleaseFrames);
        Assert.Equal(expectedHash, result.PcmSha256);
        var audibleChannel = pan == 127 ? 1 : 0;
        foreach (var (frame, expected) in new[]
                     { (0, 22), (89, 2025), (90, 2047), (191, 2047), (192, 2046), (1638, 1), (1639, 0) })
        {
            Assert.Equal(volume == 0 ? 0 : expected,
                BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(frame * 4 + audibleChannel * 2)));
            Assert.Equal(0, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(frame * 4 + (1 - audibleChannel) * 2)));
        }
    }

    [Fact]
    public void ContinuousSamePitchPreservesEveryPcmSampleButEqualTimeOffOnRestartsEnvelope()
    {
        static byte[] RenderNotes(params byte[][] notes)
        {
            var voice = Voice;
            voice[16] = 0; // Sine carrier, retaining the same analytic envelope.
            var file = SmafFile.Parse(Score(Track(1, Sequence(Join(Control(0, 0), Join(notes))), [voice])));
            using var pcm = new MemoryStream();
            SmafPortableFmRenderer.Render(file, pcm);
            return pcm.ToArray();
        }

        var baseline = RenderNotes(Note(9, 2, gate: 25), Nop(50));
        var continued = RenderNotes(Note(9, 2, gate: 25), Note(9, 2, 13, 12), Nop(37));
        var restarted = RenderNotes(Note(9, 2, gate: 13), Note(9, 2, 13, 12), Nop(37));
        Assert.Equal(baseline, continued);
        Assert.Equal(baseline.AsSpan(0, 2496 * 4).ToArray(), restarted.AsSpan(0, 2496 * 4).ToArray());
        Assert.False(baseline.AsSpan(2496 * 4).SequenceEqual(restarted.AsSpan(2496 * 4)));
    }

    [Fact]
    public void UnsupportedVoiceFailsBeforeWritingEvenWhenFramingAndSchedulingAreValid()
    {
        var voice = Voice;
        voice[5] = 1;
        var file = SmafFile.Parse(Score(Track(1, Sequence(Control(0, 0), Note(), Nop()), [voice])), TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => SmafPortableFmRenderer.Render(file, output, token: TestContext.Current.CancellationToken));
        Assert.Equal(0, output.Length);
    }
}