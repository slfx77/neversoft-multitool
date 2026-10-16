// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises the real PSS owning composition against independent ADS samples and an injectable borrowed-video decoder.</summary>
/// <param name="paths">Locates the optional unchanged THAW PS2 sample.</param>
public sealed class PssMediaDecoderProviderTests(TestPaths paths)
{
    /// <summary>The first picture remains available and original ADS samples co-start on its decoded clock rather than either PES clock.</summary>
    [Fact]
    public async Task ActualFirstPictureAnchorsBoundedPrivatePcmWithoutDroppingThePrimedFrame()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.bin");
        await File.WriteAllBytesAsync(path, ProgramStream(), token);
        var video = new PssPlaybackTestDecoder(TimeSpan.FromSeconds(7));
        var factoryCalls = 0;
        var provider = new PssMediaDecoderProvider((input, kind, actualToken) =>
        {
            Assert.Equal(path, input.PreparedPath);
            Assert.Equal("original.PSS", input.OriginalFileName);
            Assert.Equal(DecodedMediaKind.Video, kind);
            Assert.Equal(token, actualToken);
            factoryCalls++;
            return ValueTask.FromResult<IDecodedMediaDecoder?>(video);
        });
        Assert.Equal("neversoft-pss", provider.Id);
        var decoder = await provider.TryOpenAsync(new MediaDecoderInput(path, "original.PSS"), token);
        Assert.NotNull(decoder);
        await using (decoder)
        {
            Assert.Equal(1, factoryCalls);
            Assert.Equal(1, video.VideoReads);
            Assert.Equal(video.Origin, decoder.Description.TimelineOrigin);
            var audio = Assert.Single(decoder.Description.Tracks, track => track.Kind == DecodedMediaKind.Audio);
            Assert.Equal("0xa0", audio.NativeId);
            Assert.Equal("pss-ads-pcm16-engine-co-start-v1", audio.Codec);
            Assert.True(audio.IsSupported);
            Assert.NotNull(audio.Audio);
            Assert.Equal(48000, audio.Audio.SampleRate);
            Assert.Equal(2, audio.Audio.Channels);
            Assert.Equal(audio.Id, decoder.Selection.AudioTrackId);

            var first = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Assert.Equal(video.Origin, first.Timestamp);
            Assert.Equal((byte)1, first.Image.Pixels.Span[0]);
            Assert.Equal(1, video.VideoReads);
            var samples = Enumerable.Repeat(99f, 18).ToArray();
            var read = await decoder.ReadAudioAsync(samples.AsMemory(2, 10), token);
            Assert.Equal(0, read.StartFrame);
            Assert.Equal(5, read.FrameCount);
            Assert.Equal(first.Timestamp, read.Timestamp);
            Assert.Equal(99f, samples[0]);
            Assert.Equal(99f, samples[1]);
            Assert.All(samples.Skip(12), value => Assert.Equal(99f, value));
            for (var frame = 0; frame < read.FrameCount; frame++)
            {
                Assert.Equal((1000 + frame) / 32768f, samples[2 + frame * 2]);
                Assert.Equal((-2000 - frame) / 32768f, samples[3 + frame * 2]);
            }
            var nextAudio = await decoder.ReadAudioAsync(new float[2], token);
            Assert.Equal(5, nextAudio.StartFrame);
            Assert.Equal(video.Origin + MediaSampleTime.FromFrames(5, 48000), nextAudio.Timestamp);
            var second = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Assert.Equal(video.Origin + video.FrameDuration, second.Timestamp);
            Assert.Equal((byte)2, second.Image.Pixels.Span[0]);
            Assert.Equal(0, video.AudioReads);
            Assert.Equal(0, video.DisposeAttempts);
        }

        Assert.Equal(1, video.DisposeAttempts);
        Assert.True(File.Exists(path));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    /// <summary>Audio chooses its exact complete-frame boundary once and the video seek receives that same source-clock position.</summary>
    [Fact]
    public async Task SeekRounds417TicksToTheSecondPcmFrameWithoutRoundingItAgain()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "seek.pss");
        await File.WriteAllBytesAsync(path, ProgramStream(), token);
        var video = new PssPlaybackTestDecoder();
        await using var decoder = await Provider(video).TryOpenAsync(new MediaDecoderInput(path, "seek.pss"), token);
        Assert.NotNull(decoder);
        var selection = decoder.Selection;

        var position = await decoder.SeekAsync(new DecodedMediaSeekRequest(
            video.Origin + TimeSpan.FromTicks(417), selection), token);

        Assert.Equal(video.Origin + TimeSpan.FromTicks(416), position.Position);
        Assert.Equal(selection, position.Selection);
        var seek = Assert.Single(video.Seeks);
        Assert.Equal(position.Position, seek.Position);
        Assert.Equal(new DecodedMediaTrackSelection("picture", null), seek.Selection);
        var samples = new float[2];
        var audio = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(2, audio.StartFrame);
        Assert.Equal(position.Position, audio.Timestamp);
        Assert.Equal(1002 / 32768f, samples[0]);
        Assert.Equal(-2002 / 32768f, samples[1]);
        Assert.Equal(0, video.AudioReads);
    }

    /// <summary>Unqualified source envelopes retire the opened video instead of substituting silence or guessed PCM timing.</summary>
    /// <param name="variant">A valid extraction envelope outside the narrow playback profile.</param>
    [Theory]
    [InlineData("raw-prefix")]
    [InlineData("other-audio")]
    [InlineData("additional-video")]
    public async Task UnqualifiedSourcesDeclineAfterRetiringTheOpenedVideo(string variant)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "candidate.pss");
        var bytes = ProgramStream(enginePrefix: variant != "raw-prefix");
        if (variant == "other-audio")
        {
            bytes = PssPlaybackTestData.Join(bytes, PssPlaybackTestData.Packet(0xC0, [1]));
        }
        else if (variant == "additional-video")
        {
            bytes = PssPlaybackTestData.Join(bytes, PssPlaybackTestData.Pes(0xE1, [1], 3938));
        }
        await File.WriteAllBytesAsync(path, bytes, token);
        var video = new PssPlaybackTestDecoder();
        var provider = Provider(video);

        Assert.Null(await provider.TryOpenAsync(new MediaDecoderInput(path, "candidate.pss"), token));

        Assert.Equal(1, video.DisposeAttempts);
        Assert.Equal(0, video.AudioReads);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    /// <summary>The selected decoded picture must correspond to the source's native MPEG picture occurrence.</summary>
    /// <param name="variant">The unsupported decoded picture identity, selection, or empty result.</param>
    [Theory]
    [InlineData("wrong-native-id")]
    [InlineData("wrong-codec")]
    [InlineData("unsupported")]
    [InlineData("unselected")]
    [InlineData("empty-video")]
    public async Task IncompletePictureAdmissionCannotSupplyAnAudioClock(string variant)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "candidate.pss");
        await File.WriteAllBytesAsync(path, ProgramStream(), token);
        var video = new PssPlaybackTestDecoder();
        var track = video.Description.Tracks[0];
        switch (variant)
        {
            case "wrong-native-id": track = track with { NativeId = "0x1e1" }; break;
            case "wrong-codec": track = track with { Codec = "mpeg1video" }; break;
            case "unsupported": track = track with { IsSupported = false, UnsupportedReason = "unavailable" }; break;
            case "unselected": video.Selection = new DecodedMediaTrackSelection(null, null); break;
            case "empty-video": video.FrameCount = 0; break;
            default: throw new ArgumentOutOfRangeException(nameof(variant));
        }
        video.Description = video.Description with { Tracks = [track] };

        Assert.Null(await Provider(video).TryOpenAsync(new MediaDecoderInput(path, "candidate.pss"), token));

        Assert.Equal(1, video.DisposeAttempts);
    }

    /// <summary>A complete source with no audio remains a video-only session rather than acquiring invented ADS metadata.</summary>
    [Fact]
    public async Task GenuinelySilentVideoRetainsItsOriginalSelectedPicture()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "silent.pss");
        await File.WriteAllBytesAsync(path, PssPlaybackTestData.Pes(0xE0, [1], 3938), token);
        var video = new PssPlaybackTestDecoder();
        var decoder = await Provider(video).TryOpenAsync(new MediaDecoderInput(path, "silent.pss"), token);
        Assert.NotNull(decoder);
        await using (decoder)
        {
            Assert.Equal(DecodedMediaKind.Video, Assert.Single(decoder.Description.Tracks).Kind);
            Assert.Null(decoder.Selection.AudioTrackId);
            Assert.NotNull(await decoder.ReadVideoAsync(token));
        }
        Assert.Equal(1, video.DisposeAttempts);
    }

    /// <summary>Recognized malformed ADS remains a parsing failure and still drains the opened video decoder.</summary>
    [Fact]
    public async Task MalformedAudioPreservesInputFailureAndRetiresVideo()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "malformed.pss");
        await File.WriteAllBytesAsync(path, PssPlaybackTestData.Join(PssPlaybackTestData.Pes(0xE0, [1], 3938),
            PssPlaybackTestData.Private("not ADS"u8, 3938, enginePrefix: true)), token);
        var video = new PssPlaybackTestDecoder();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Provider(video).TryOpenAsync(new MediaDecoderInput(path, "malformed.pss"), token).AsTask());

        Assert.Equal(1, video.DisposeAttempts);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    /// <summary>No available typed video decoder declines before opening a missing prepared input.</summary>
    [Fact]
    public async Task MissingVideoDecoderDoesNotOpenPreparedSource()
    {
        var calls = 0;
        var provider = new PssMediaDecoderProvider((_, kind, _) =>
        {
            Assert.Equal(DecodedMediaKind.Video, kind);
            calls++;
            return ValueTask.FromResult<IDecodedMediaDecoder?>(null);
        });
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.pss");

        Assert.Null(await provider.TryOpenAsync(new MediaDecoderInput(path, "missing.pss"),
            TestContext.Current.CancellationToken));

        Assert.Equal(1, calls);
        Assert.False(File.Exists(path));
    }

    /// <summary>Unrelated context and pre-cancellation cannot start a video decoder or touch an unavailable source.</summary>
    [Fact]
    public async Task UnrelatedAndPreCanceledInputsDoNotInvokeTheVideoFactory()
    {
        var provider = new PssMediaDecoderProvider((_, _, _) =>
            throw new InvalidOperationException("No decoder may start for this input."));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.bin");
        Assert.Null(await provider.TryOpenAsync(new MediaDecoderInput(path, "unrelated.bin"),
            TestContext.Current.CancellationToken));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(path, "original.pss"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(File.Exists(path));
    }

    /// <summary>Priming cancellation retires the returned video before propagating the exact caller token.</summary>
    [Fact]
    public async Task CancellationDuringFirstPictureAdmissionDrainsVideo()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "candidate.pss");
        await File.WriteAllBytesAsync(path, ProgramStream(), token);
        using var cancellation = new CancellationTokenSource();
        var video = new PssPlaybackTestDecoder
        {
            VideoRead = actual =>
            {
                cancellation.Cancel();
                actual.ThrowIfCancellationRequested();
                return ValueTask.FromResult<VideoFrame?>(null);
            }
        };

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Provider(video).TryOpenAsync(new MediaDecoderInput(path, "candidate.pss"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, video.DisposeAttempts);
    }

    /// <summary>A failed rejected-video close preserves the exact partial owner and permits only explicit retirement retry.</summary>
    [Fact]
    public async Task FailedRejectedVideoCloseRetainsItsOwnerWithoutImmediateRetry()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "candidate.pss");
        await File.WriteAllBytesAsync(path, ProgramStream(enginePrefix: false), token);
        var expected = new IOException("video still has outstanding work");
        var video = new PssPlaybackTestDecoder
        {
            Retire = attempt =>
            {
                if (attempt == 1)
                {
                    throw expected;
                }
            }
        };

        var failure = await Assert.ThrowsAsync<IOException>(() =>
            Provider(video).TryOpenAsync(new MediaDecoderInput(path, "candidate.pss"), token).AsTask());

        Assert.Same(expected, failure);
        Assert.Equal(1, video.DisposeAttempts);
        var retained = Assert.IsAssignableFrom<IDecodedMediaDecoder>(
            failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        await retained.DisposeAsync();
        await retained.DisposeAsync();
        Assert.Equal(2, video.DisposeAttempts);
    }

    /// <summary>Checks the real unchanged THAW sample through installed optional FFmpeg video plus application-owned private PCM.</summary>
    [Fact]
    public async Task RepresentativeThawPssProvidesRealPictureAndPrivatePcmWhenToolsAreInstalled()
    {
        var path = paths.SampleBuildsDir is { } root
            ? Path.Combine(root, "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "MOVIES", "ATVI.PSS")
            : string.Empty;
        Assert.SkipWhen(!File.Exists(path), "Representative THAW PS2 PSS sample not found.");
        var suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        var installed = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
            .Select(entry => entry.Trim().Trim('"'))
            .Any(directory => Path.IsPathFullyQualified(directory) &&
                File.Exists(Path.Combine(directory, "ffmpeg" + suffix)) &&
                File.Exists(Path.Combine(directory, "ffprobe" + suffix)));
        Assert.SkipUnless(installed, "Optional FFmpeg and ffprobe pair not installed on the absolute PATH.");
        var token = TestContext.Current.CancellationToken;
        await using var decoder = await new PssMediaDecoderProvider().TryOpenAsync(
            new MediaDecoderInput(path, "ATVI.PSS"), token);
        Assert.NotNull(decoder);

        var picture = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
        var samples = new float[2 * 997];
        var audio = await decoder.ReadAudioAsync(samples, token);

        Assert.True(picture.Image.Width > 0);
        Assert.True(picture.Image.Height > 0);
        Assert.Equal(0, audio.StartFrame);
        Assert.Equal(997, audio.FrameCount);
        Assert.Equal(-3 / 32768f, samples[0]);
        Assert.Equal(-2 / 32768f, samples[1]);
        Assert.Equal(0f, samples[2]);
        Assert.Equal(2 / 32768f, samples[3]);
        Assert.Equal(picture.Timestamp, audio.Timestamp);
        Assert.Equal(picture.Timestamp, decoder.Description.TimelineOrigin);
        Assert.Equal("pss-ads-pcm16-engine-co-start-v1",
            Assert.Single(decoder.Description.Tracks, track => track.Kind == DecodedMediaKind.Audio).Codec);
    }

    /// <summary>Injects the existing selected-picture fixture while retaining the provider's real preparation and composition.</summary>
    /// <param name="video">The exact opened video decoder returned by the typed factory.</param>
    /// <returns>The real application provider with only external picture decoding substituted.</returns>
    private static PssMediaDecoderProvider Provider(PssPlaybackTestDecoder video)
    {
        return new PssMediaDecoderProvider((_, kind, _) =>
        {
            Assert.Equal(DecodedMediaKind.Video, kind);
            return ValueTask.FromResult<IDecodedMediaDecoder?>(video);
        });
    }

    /// <summary>Builds two independently authored signed PCM lanes in the engine's 512-byte physical interleave.</summary>
    /// <param name="enginePrefix">Whether every ADS packet carries the qualified FF/native-ID/00/00 prefix.</param>
    /// <returns>A tiny picture/private-ADS program stream with deliberately unequal nonzero packet timestamps.</returns>
    private static byte[] ProgramStream(bool enginePrefix = true)
    {
        var body = new byte[1024];
        for (var frame = 0; frame < 256; frame++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(frame * 2, 2), checked((short)(1000 + frame)));
            BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(512 + frame * 2, 2), checked((short)(-2000 - frame)));
        }
        return PssPlaybackTestData.Join(PssPlaybackTestData.Pes(0xE0, [1], 3938),
            PssPlaybackTestData.Private(PssStreamingTestData.CreateAds(body, 2, 512), 90000,
                enginePrefix: enginePrefix));
    }
}
