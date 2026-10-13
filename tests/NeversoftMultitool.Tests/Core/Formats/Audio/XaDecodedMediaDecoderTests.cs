using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks direct XA playback identity, coordinated replay and decoder-owned cursor retirement.</summary>
public sealed class XaDecodedMediaDecoderTests
{
    /// <summary>Original XA channel identity survives the portable track contract and exact replay through exclusive EOF.</summary>
    [Fact]
    public async Task OriginalChannelIdentityAndReplayPreserveLegacyPcm()
    {
        var token = TestContext.Current.CancellationToken;
        var data = XaPlaybackTestData.Create("seven");
        var expected = XaPlaybackTestData.Reference(data);
        using var input = new StrObservedStream(data) { MaximumRead = 7, HeadersOnly = true };
        await using var decoder = new XaDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        var track = Assert.Single(decoder.Description.Tracks);
        Assert.Equal("audio:xa:channel:7", track.Id);
        Assert.Equal(DecodedMediaKind.Audio, track.Kind);
        Assert.True(track.IsSupported);
        Assert.Equal(new DecodedAudioFormat(37800, 2), track.Audio);
        Assert.Equal(DecodedMediaSeekKind.Replay, decoder.Description.SeekKind);
        Assert.Equal(new DecodedMediaTrackSelection(null, track.Id), decoder.Selection);
        Assert.InRange(input.MaximumRequest, 1, 8);
        input.HeadersOnly = false;
        Assert.Null(await decoder.ReadVideoAsync(token));
        var first = new float[6];
        Assert.Equal(3, (await decoder.ReadAudioAsync(first, token)).FrameCount);
        XaPlaybackTestData.AssertSamples(expected.Samples, first, 0, 2);

        var position = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(60), decoder.Selection), token);
        Assert.Equal(TimeSpan.FromMilliseconds(60), position.Position);
        var replayed = new float[14];
        var replay = await decoder.ReadAudioAsync(replayed, token);
        Assert.Equal(2268, replay.StartFrame);
        XaPlaybackTestData.AssertSamples(expected.Samples, replayed, 2268, 2);

        await decoder.SeekAsync(new DecodedMediaSeekRequest(decoder.Description.Duration!.Value, decoder.Selection), token);
        var eof = await decoder.ReadAudioAsync(new float[2], token);
        Assert.Equal(expected.Samples.Length / 2, eof.StartFrame);
        Assert.Equal(0, eof.FrameCount);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        Assert.Equal(0, (await decoder.ReadAudioAsync(first, token)).StartFrame);
        XaPlaybackTestData.AssertSamples(expected.Samples, first, 0, 2);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Rejected replacement or deselection leaves the fixed original channel and its next PCM frame unchanged.</summary>
    [Fact]
    public async Task SelectionUsesOriginalIdentityWithoutSilentlyAcceptingAudioZero()
    {
        var token = TestContext.Current.CancellationToken;
        var data = XaPlaybackTestData.Create("seven");
        var expected = XaPlaybackTestData.Reference(data);
        using var input = new StrObservedStream(data);
        await using var decoder = new XaDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        var selected = decoder.Selection;
        Assert.Equal(1, (await decoder.ReadAudioAsync(new float[2], token)).FrameCount);
        await Assert.ThrowsAsync<NotSupportedException>(async () => await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.Zero, new DecodedMediaTrackSelection(null, "audio:0")), token));
        Assert.Equal(selected, decoder.Selection);
        var next = new float[2];
        Assert.Equal(1, (await decoder.ReadAudioAsync(next, token)).StartFrame);
        XaPlaybackTestData.AssertSamples(expected.Samples, next, 1, 2);
        await Assert.ThrowsAsync<NotSupportedException>(async () => await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.Zero, new DecodedMediaTrackSelection(null, null)), token));
        Assert.Equal(selected, decoder.Selection);
        Assert.Equal(2, (await decoder.ReadAudioAsync(next, token)).StartFrame);
        XaPlaybackTestData.AssertSamples(expected.Samples, next, 2, 2);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, selected), token);
        Assert.Equal(0, (await decoder.ReadAudioAsync(next, token)).StartFrame);
        XaPlaybackTestData.AssertSamples(expected.Samples, next, 0, 2);
    }

    /// <summary>Normal decoder disposal closes its owned cursor and leaves explicitly borrowed cursors open.</summary>
    /// <param name="leaveOpen">Whether the input remains owned by the test caller.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalHonorsInputOwnership(bool leaveOpen)
    {
        using var input = new StrObservedStream(XaPlaybackTestData.Create("mono"));
        await using var decoder = new XaDecodedMediaDecoder(input, leaveOpen, TestContext.Current.CancellationToken);

        await decoder.DisposeAsync();

        Assert.Equal(!leaveOpen, input.WasDisposed);
    }

    /// <summary>A constructor failure keeps its original unsupported error and exposes a failed input owner for retry.</summary>
    [Fact]
    public async Task FailedConstructionRetainsInputWhenCloseFails()
    {
        var data = XaPlaybackTestData.Create("mono");
        data[3] = 0x10;
        data[7] = 0x10;
        using var input = new AudioRetirementTestStream(data)
        {
            CloseFailure = new IOException("XA constructor input remains held."), CloseFailuresRemaining = 1
        };

        var failure = Assert.Throws<NotSupportedException>(() =>
            new XaDecodedMediaDecoder(input, cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(input.Closed);
        var retained = Assert.IsAssignableFrom<IDecodedMediaDecoder>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        await retained.DisposeAsync();
        Assert.True(input.Closed);
        Assert.Equal(2, input.DisposeAttempts);
    }
}
