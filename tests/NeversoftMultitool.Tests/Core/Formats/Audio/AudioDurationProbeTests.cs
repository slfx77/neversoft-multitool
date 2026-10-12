using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class AudioDurationProbeTests
{
    private const int XaSectorSize = 2336;
    private const int XaSamplesPerSector = 18 * 8 * 28;

    /// <summary>Source-backed PMF duration keeps the original decoded timeline and nullable silent or malformed policy.</summary>
    /// <param name="kind">Zero selects a soundtrack, one selects video-only and two selects malformed input.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ProbePmfMatchesOriginalNullableDuration(int kind)
    {
        var data = kind switch
        {
            0 => PsmfTestBuilder.Create(3, 568, splitPayload: true),
            1 => PsmfTestBuilder.CreateVideoOnly(),
            _ => "invalid"u8.ToArray()
        };
        using var cursor = new EncodedVideoTestCursor(data);
        using var source = new WavePassThroughTestSource("duration.pmf", () => cursor);

        var actual = AudioDurationProbe.ProbePmf(source, TestContext.Current.CancellationToken);

        double? expected = kind == 0 ? 3 * 2048 / 44_100.0 : null;
        Assert.Equal(expected, actual);
        Assert.Equal(AudioDurationProbe.Probe("PMF", data), actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(cursor.CanRead);
        Assert.False(source.Disposed);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(0, cursor.MetadataReads);
    }

    /// <summary>Cancellation inside PMF duration preparation remains the original token rather than unknown metadata.</summary>
    [Fact]
    public void ProbePmfCancellationRetiresCursorAndPreservesOriginalToken()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new EncodedVideoTestCursor(PsmfTestBuilder.Create(2, 568))
        {
            AfterFirstRead = cancellation.Cancel
        };
        using var source = new WavePassThroughTestSource("cancel-duration.pmf", () => cursor);

        var actual = Assert.Throws<OperationCanceledException>(() =>
            AudioDurationProbe.ProbePmf(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.False(cursor.CanRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    [Fact]
    public void Probe_RawXaUsesDecoderStereoTimeline()
    {
        var raw = new byte[128 * 3];
        raw[0] = 0x11; // keep it out of the repeated-subheader route

        var duration = AudioDurationProbe.Probe("XA", raw);

        Assert.Equal(3 * 112 / 37800.0, duration);
    }

    [Fact]
    public void Probe_SectoredXaUsesLongestChannelRatherThanSum()
    {
        var data = CreateSectoredXa((1, 0), (2, 0), (1, 0), (1, 0));

        var duration = AudioDurationProbe.Probe("XA", data);

        Assert.Equal(3.0 * XaSamplesPerSector / 37800, duration);
    }

    [Fact]
    public void Probe_MultiTrackVidUsesLongestTrackRatherThanSum()
    {
        var data = Vid1TestBuilder.CreateMultiTrackVid1(
            2,
            static _ => 1000,
            static _ => 1,
            static index => index == 0 ? 250 : 750);

        var duration = AudioDurationProbe.Probe("VID", data);

        Assert.Equal(0.75, duration);
    }

    [Theory]
    [InlineData("VAB")]
    [InlineData("KAT")]
    [InlineData("unknown")]
    public void Probe_FormatsWithoutOneParentTimelineReturnNull(string format)
    {
        Assert.Null(AudioDurationProbe.Probe(format, []));
    }

    [Theory]
    [InlineData(56L, 22050, 56 / 22050.0)]
    [InlineData(null, 22050, null)]
    [InlineData(56L, 0, null)]
    public void FromDecodedFrames_RequiresFramesAndRate(long? frames, int rate, double? expected)
    {
        Assert.Equal(expected, AudioDurationProbe.FromDecodedFrames(frames, rate));
    }

    [Fact]
    public void Probe_InvalidBytesReturnNull()
    {
        Assert.Null(AudioDurationProbe.Probe("ADX", [0x80]));
        Assert.Null(AudioDurationProbe.Probe("AT3", "RIFF\0\0\0\0WAVE"u8.ToArray()));
        Assert.Null(AudioDurationProbe.Probe("PSS", []));
        Assert.Null(AudioDurationProbe.Probe("VID", []));
    }

    private static byte[] CreateSectoredXa(params (int Channel, byte Coding)[] sectors)
    {
        var data = new byte[sectors.Length * XaSectorSize];
        for (var sectorIndex = 0; sectorIndex < sectors.Length; sectorIndex++)
        {
            var offset = sectorIndex * XaSectorSize;
            data[offset + 1] = (byte)sectors[sectorIndex].Channel;
            data[offset + 2] = 0x64;
            data[offset + 3] = sectors[sectorIndex].Coding;
            data.AsSpan(offset, 4).CopyTo(data.AsSpan(offset + 4, 4));
        }

        return data;
    }
}
