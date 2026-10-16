// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks the actual PSMF provider's source-clock composition and ordered ownership with independent decoded components.</summary>
/// <param name="paths">Locates the optional unchanged original PSP movie.</param>
public sealed class PsmfMediaDecoderProviderTests(TestPaths paths)
{
    /// <summary>Original private audio keeps its lead-in, original identity, complete PCM capacity, and native decoder ownership.</summary>
    [Fact]
    public async Task OriginalAtracLeadInComposesWithH264WithoutTrimmingSamplesOrPrimingVideoAgain()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.bin");
        var original = ProgramStream();
        await File.WriteAllBytesAsync(path, original, token);
        var reference = new AssetReference("archive-generation-7", "movies/shaba.pmf", "entry:17:language:en");
        var video = Video();
        var audio = new PsmfPlaybackTestDecoder();
        var calls = new List<DecodedMediaKind>();
        string? omaPath = null;
        var provider = new PsmfMediaDecoderProvider(async (input, kind, actualToken) =>
        {
            calls.Add(kind);
            Assert.Equal(token, actualToken);
            Assert.Same(reference, input.AssetReference);
            if (kind == DecodedMediaKind.Video)
            {
                Assert.Equal(path, input.PreparedPath);
                return video;
            }
            omaPath = input.PreparedPath;
            Assert.NotEqual(path, omaPath);
            Assert.Equal(Path.GetFileName(omaPath), input.OriginalFileName);
            Assert.Equal(".oma", Path.GetExtension(omaPath));
            var oma = await File.ReadAllBytesAsync(omaPath, actualToken);
            Assert.Equal(128, oma.Length);
            Assert.True(oma.AsSpan(0, 4).SequenceEqual("EA3\0"u8));
            Assert.Equal((ushort)0x2801, BinaryPrimitives.ReadUInt16BigEndian(oma.AsSpan(34)));
            Assert.All(oma.Skip(96), value => Assert.Equal((byte)0xA7, value));
            return audio;
        });
        Assert.Equal("neversoft-psmf", provider.Id);
        var requirements = new MediaDecoderRequirements([
            new MediaTrackRequirement(DecodedMediaKind.Video), new MediaTrackRequirement(DecodedMediaKind.Audio)
        ]);
        var decoder = await provider.TryOpenAsync(new MediaDecoderInput(path, "original.PMF", reference, requirements), token);
        Assert.NotNull(decoder);
        await using (decoder)
        {
            Assert.Equal([DecodedMediaKind.Video, DecodedMediaKind.Audio], calls);
            Assert.Equal(0, video.VideoReads);
            Assert.True(requirements.IsSatisfiedBy(decoder.Description, decoder.Selection));
            var selectedVideo = Assert.Single(decoder.Description.Tracks, track => track.Kind == DecodedMediaKind.Video);
            var selectedAudio = Assert.Single(decoder.Description.Tracks, track => track.Kind == DecodedMediaKind.Audio);
            Assert.Equal("h264", selectedVideo.Codec);
            Assert.Equal("0x1e0", selectedVideo.NativeId);
            Assert.Equal("psmf-private:0x00", selectedAudio.Id);
            Assert.Equal("atrac3p", selectedAudio.Codec);
            Assert.Equal("0x00", selectedAudio.NativeId);
            Assert.Equal(new DecodedAudioFormat(44_100, 2), selectedAudio.Audio);
            Assert.Equal(new DecodedMediaTrackSelection(selectedVideo.Id, selectedAudio.Id), decoder.Selection);
            Assert.Equal(AudioOrigin, decoder.Description.TimelineOrigin);

            var picture = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Assert.Equal(TimeSpan.FromSeconds(1), picture.Timestamp);
            Assert.Equal((byte)1, picture.Image.Pixels.Span[0]);
            Assert.Equal(1, video.VideoReads);
            var samples = Enumerable.Repeat(99f, 2 * 997 + 4).ToArray();
            var totalFrames = 0;
            while (true)
            {
                var read = await decoder.ReadAudioAsync(samples.AsMemory(2, 2 * 997), token);
                Assert.Equal(totalFrames, read.StartFrame);
                Assert.Equal(SourceTime(totalFrames), read.Timestamp);
                Assert.Equal(99f, samples[0]);
                Assert.Equal(99f, samples[1]);
                Assert.Equal(99f, samples[^2]);
                Assert.Equal(99f, samples[^1]);
                if (read.FrameCount == 0)
                {
                    break;
                }
                Assert.InRange(read.FrameCount, 1, 997);
                for (var frame = 0; frame < read.FrameCount; frame++)
                {
                    var expected = (totalFrames + frame + 1) / 8192f;
                    Assert.Equal(expected, samples[2 + frame * 2]);
                    Assert.Equal(-expected, samples[3 + frame * 2]);
                }
                totalFrames += read.FrameCount;
            }
            Assert.Equal(4096, totalFrames);
            Assert.Equal(0, video.AudioReads);
            Assert.Equal(0, audio.VideoReads);
            Assert.True(File.Exists(omaPath));
        }

        Assert.Equal(1, video.DisposeAttempts);
        Assert.Equal(1, audio.DisposeAttempts);
        Assert.False(File.Exists(omaPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(original.Length, exclusive.Length);
    }

    /// <summary>A common source seek maps back to the original zero-origin PCM cursor once and aligns video to the returned audio position.</summary>
    [Fact]
    public async Task SeekUsesOriginalSampleFramesAndOneSharedSourceClock()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "seek.pmf");
        await File.WriteAllBytesAsync(path, ProgramStream(), token);
        var video = Video();
        var audio = new PsmfPlaybackTestDecoder();
        await using var decoder = await Provider(video, audio).TryOpenAsync(new MediaDecoderInput(path, "seek.pmf"), token);
        Assert.NotNull(decoder);
        var requested = AudioOrigin + TimeSpan.FromMilliseconds(40);

        var actual = await decoder.SeekAsync(new DecodedMediaSeekRequest(requested, decoder.Selection), token);

        Assert.Equal(requested, actual.Position);
        Assert.Equal(decoder.Selection, actual.Selection);
        var audioSeek = Assert.Single(audio.Seeks);
        Assert.Equal(TimeSpan.Zero, audioSeek.Position);
        Assert.Equal(new DecodedMediaTrackSelection(null, "stream:0"), audioSeek.Selection);
        var videoSeek = Assert.Single(video.Seeks);
        Assert.Equal(TimeSpan.FromSeconds(1), videoSeek.Position);
        Assert.Equal(new DecodedMediaTrackSelection("picture", null), videoSeek.Selection);
        var samples = new float[4];
        var read = await decoder.ReadAudioAsync(samples, token);
        Assert.Equal(1764, read.StartFrame);
        Assert.Equal(requested, read.Timestamp);
        Assert.Equal(1765 / 8192f, samples[0]);
        Assert.Equal(-1765 / 8192f, samples[1]);
    }

    /// <summary>A source with no declared or observed soundtrack retains only its selected H.264 component and prepares no private audio.</summary>
    [Fact]
    public async Task GenuinelySilentPsmfRemainsVideoOnlyWithoutAnOmaStage()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "silent.pmf");
        var original = PsmfPlaybackTestData.Container([PsmfPlaybackTestData.Declaration(0xE0)],
            PsmfPlaybackTestData.Video());
        await File.WriteAllBytesAsync(path, original, token);
        var video = Video();
        var calls = 0;
        var provider = new PsmfMediaDecoderProvider((input, kind, actualToken) =>
        {
            Assert.Equal(path, input.PreparedPath);
            Assert.Equal(DecodedMediaKind.Video, kind);
            Assert.Equal(token, actualToken);
            calls++;
            return ValueTask.FromResult<IDecodedMediaDecoder?>(video);
        });

        var decoder = await provider.TryOpenAsync(new MediaDecoderInput(path, "silent.pmf"), token);

        Assert.NotNull(decoder);
        await using (decoder)
        {
            Assert.Equal(1, calls);
            Assert.Equal(DecodedMediaKind.Video, Assert.Single(decoder.Description.Tracks).Kind);
            Assert.Equal(new DecodedMediaTrackSelection("picture", null), decoder.Selection);
            var picture = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Assert.Equal(TimeSpan.FromSeconds(1), picture.Timestamp);
            Assert.Equal(0, video.AudioReads);
            Assert.Equal([path], Directory.GetFiles(directory.Path));
        }

        Assert.Equal(1, video.DisposeAttempts);
        Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(original.Length, exclusive.Length);
    }

    /// <summary>Incomplete actual components or an unproven clock decline only after every returned child and private stage retires.</summary>
    /// <param name="variant">The independently varied codec, occurrence, track support, or source-clock gap.</param>
    [Theory]
    [InlineData("missing-audio")]
    [InlineData("wrong-audio-codec")]
    [InlineData("wrong-audio-rate")]
    [InlineData("unsupported-audio")]
    [InlineData("unselected-audio")]
    [InlineData("wrong-video-id")]
    [InlineData("wrong-video-codec")]
    [InlineData("missing-clock")]
    public async Task IncompleteSourcesDeclineWithoutLeakingPrivateStages(string variant)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "candidate.pmf");
        var original = ProgramStream(clock: variant != "missing-clock");
        await File.WriteAllBytesAsync(path, original, token);
        var video = Video();
        var audio = new PsmfPlaybackTestDecoder();
        var audioTrack = audio.Description.Tracks[0];
        switch (variant)
        {
            case "wrong-audio-codec": audioTrack = audioTrack with { Codec = "aac" }; break;
            case "wrong-audio-rate": audioTrack = audioTrack with { Audio = new DecodedAudioFormat(48_000, 2) }; break;
            case "unsupported-audio": audioTrack = audioTrack with { IsSupported = false, UnsupportedReason = "unavailable" }; break;
            case "unselected-audio": audio.Selection = new DecodedMediaTrackSelection(null, null); break;
            case "wrong-video-id":
                video.Description = video.Description with { Tracks = [video.Description.Tracks[0] with { NativeId = "0x1e1" }] };
                break;
            case "wrong-video-codec":
                video.Description = video.Description with { Tracks = [video.Description.Tracks[0] with { Codec = "mpeg2video" }] };
                break;
        }
        audio.Description = audio.Description with { Tracks = [audioTrack] };
        var opened = new List<IDecodedMediaDecoder>();
        string? omaPath = null;
        var provider = new PsmfMediaDecoderProvider((input, kind, _) =>
        {
            if (kind == DecodedMediaKind.Video)
            {
                opened.Add(video);
                return ValueTask.FromResult<IDecodedMediaDecoder?>(video);
            }
            omaPath = input.PreparedPath;
            Assert.True(File.Exists(omaPath));
            if (variant == "missing-audio")
            {
                return ValueTask.FromResult<IDecodedMediaDecoder?>(null);
            }
            opened.Add(audio);
            return ValueTask.FromResult<IDecodedMediaDecoder?>(audio);
        });

        Assert.Null(await provider.TryOpenAsync(new MediaDecoderInput(path, "candidate.pmf"), token));

        Assert.Equal(opened.Contains(video) ? 1 : 0, video.DisposeAttempts);
        Assert.Equal(opened.Contains(audio) ? 1 : 0, audio.DisposeAttempts);
        Assert.False(File.Exists(omaPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(original.Length, exclusive.Length);
    }

    /// <summary>An extension cannot cause unrelated bytes to acquire fake decoded tracks.</summary>
    [Fact]
    public async Task UnrecognizedPmfBytesNeverReachTheComponentFactory()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "unrelated.pmf");
        await File.WriteAllBytesAsync(path, "This is not a PSMF container."u8.ToArray(), token);
        var provider = new PsmfMediaDecoderProvider((_, _, _) =>
            throw new InvalidOperationException("An extension is not a detected PSMF container."));

        Assert.Null(await provider.TryOpenAsync(new MediaDecoderInput(path, "unrelated.pmf"), token));

        Assert.True(File.Exists(path));
    }

    /// <summary>A missing original input stays a source I/O failure rather than being hidden by component unavailability.</summary>
    [Fact]
    public async Task MissingOriginalInputCannotBecomeAnUnavailableCodecDecline()
    {
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "missing.pmf");
        var provider = new PsmfMediaDecoderProvider((_, _, _) =>
            throw new InvalidOperationException("The original input must be opened before its components are admitted."));

        var failure = await Assert.ThrowsAsync<FileNotFoundException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(path, "missing.pmf"), TestContext.Current.CancellationToken).AsTask());

        Assert.Equal(path, failure.FileName);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    /// <summary>Pre-cancellation preserves its token without opening even a missing original source or invoking an external component.</summary>
    [Fact]
    public async Task PreCancellationDoesNotOpenInputsOrComponents()
    {
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "missing.pmf");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var provider = new PsmfMediaDecoderProvider((_, _, _) =>
            throw new InvalidOperationException("Canceled opening must not invoke a component."));

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.TryOpenAsync(
            new MediaDecoderInput(path, "missing.pmf"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    /// <summary>Recognized truncated compressed audio stays malformed instead of becoming an unsupported-codec decline.</summary>
    [Fact]
    public async Task MalformedOriginalAudioPreservesTheParserFailure()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "malformed.pmf");
        var frame = PsmfTimingTestData.Frame();
        var bytes = PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xE0), PsmfPlaybackTestData.Declaration(0xBD)],
            PsmfPlaybackTestData.Video(), PsmfTimingTestData.Packet(frame.AsSpan(0, 23)));
        await File.WriteAllBytesAsync(path, bytes, token);
        var video = Video();
        var returnedVideo = false;
        var provider = new PsmfMediaDecoderProvider((_, kind, _) =>
        {
            Assert.Equal(DecodedMediaKind.Video, kind);
            returnedVideo = true;
            return ValueTask.FromResult<IDecodedMediaDecoder?>(video);
        });

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() =>
            provider.TryOpenAsync(new MediaDecoderInput(path, "malformed.pmf"), token).AsTask());

        Assert.Equal("PSMF ATRAC3+ stream ends in a partial frame", failure.Message);
        Assert.Equal(returnedVideo ? 1 : 0, video.DisposeAttempts);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, token));
    }

    /// <summary>Component I/O stays the same exception and all successfully returned earlier components retire before propagation.</summary>
    /// <param name="audioFailure">Whether the failure happens after the private OMA has been generated.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ComponentReadFailuresCannotTurnIntoFallbackDeclines(bool audioFailure)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "failed.pmf");
        var original = ProgramStream();
        await File.WriteAllBytesAsync(path, original, token);
        var expected = new IOException("The selected component failed reading its retained input.");
        var video = Video();
        string? omaPath = null;
        var provider = new PsmfMediaDecoderProvider((input, kind, _) =>
        {
            if (kind == DecodedMediaKind.Audio)
            {
                omaPath = input.PreparedPath;
                Assert.True(File.Exists(omaPath));
                throw expected;
            }
            if (!audioFailure)
            {
                throw expected;
            }
            return ValueTask.FromResult<IDecodedMediaDecoder?>(video);
        });

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            provider.TryOpenAsync(new MediaDecoderInput(path, "failed.pmf"), token).AsTask());

        Assert.Same(expected, actual);
        Assert.Equal(audioFailure ? 1 : 0, video.DisposeAttempts);
        Assert.False(File.Exists(omaPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
    }

    /// <summary>Original caller cancellation drains returned children and private files before propagating its token.</summary>
    [Fact]
    public async Task CancellationAfterOpeningPrivateAudioRetiresBothChildrenAndTheStage()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "canceled.pmf");
        await File.WriteAllBytesAsync(path, ProgramStream(), testToken);
        using var cancellation = new CancellationTokenSource();
        var video = Video();
        var audio = new PsmfPlaybackTestDecoder();
        string? omaPath = null;
        var provider = new PsmfMediaDecoderProvider((input, kind, _) =>
        {
            if (kind == DecodedMediaKind.Video)
            {
                return ValueTask.FromResult<IDecodedMediaDecoder?>(video);
            }
            omaPath = input.PreparedPath;
            Assert.True(File.Exists(omaPath));
            cancellation.Cancel();
            return ValueTask.FromResult<IDecodedMediaDecoder?>(audio);
        });

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.TryOpenAsync(new MediaDecoderInput(path, "canceled.pmf"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, video.DisposeAttempts);
        Assert.Equal(1, audio.DisposeAttempts);
        Assert.False(File.Exists(omaPath));
        Assert.True(File.Exists(path));
    }

    /// <summary>A failed child drain retains the actual private stage behind the partial decoder until that same drain succeeds on explicit retry.</summary>
    [Fact]
    public async Task FailedRejectedChildRetirementKeepsItsPrivateInputOwnedAndRetryable()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "rejected.pmf");
        await File.WriteAllBytesAsync(path, ProgramStream(), token);
        var expected = new IOException("The actual video decoder is still draining.");
        var video = Video();
        video.Retire = attempt =>
        {
            if (attempt == 1)
            {
                throw expected;
            }
        };
        string? omaPath = null;
        var provider = new PsmfMediaDecoderProvider((input, kind, _) =>
        {
            if (kind == DecodedMediaKind.Video)
            {
                return ValueTask.FromResult<IDecodedMediaDecoder?>(video);
            }
            omaPath = input.PreparedPath;
            Assert.True(File.Exists(omaPath));
            return ValueTask.FromResult<IDecodedMediaDecoder?>(null);
        });
        IDecodedMediaDecoder? partial = null;
        try
        {
            var failure = await Assert.ThrowsAsync<IOException>(() =>
                provider.TryOpenAsync(new MediaDecoderInput(path, "rejected.pmf"), token).AsTask());
            partial = failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] as IDecodedMediaDecoder;
            Assert.Same(expected, failure);
            Assert.Equal(1, video.DisposeAttempts);
            Assert.NotNull(partial);
            Assert.True(File.Exists(omaPath));
            Assert.True(File.Exists(path));

            await partial.DisposeAsync();
            await partial.DisposeAsync();

            Assert.Equal(2, video.DisposeAttempts);
            Assert.False(File.Exists(omaPath));
        }
        finally
        {
            if (partial is not null)
            {
                await partial.DisposeAsync();
            }
        }
    }

    /// <summary>The compact original movie supplies actual H.264 and ATRAC through installed FFmpeg without rewriting or transcoding the complete input.</summary>
    [Fact]
    public async Task OriginalShabaProvidesRealPicturePrivateAudioAndRepeatableReplayWhenToolsAreInstalled()
    {
        var path = paths.SampleBuildsDir is { } root
            ? Path.Combine(root, "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)",
                "PSP_GAME", "USRDIR", "Movies", "shaba.pmf") : string.Empty;
        Assert.SkipWhen(!File.Exists(path), "Original THUG2 Remix PSP final shaba.pmf fixture not found.");
        var suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        var installed = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
            .Select(entry => entry.Trim().Trim('"'))
            .Any(directory => Path.IsPathFullyQualified(directory) &&
                File.Exists(Path.Combine(directory, "ffmpeg" + suffix)) &&
                File.Exists(Path.Combine(directory, "ffprobe" + suffix)));
        Assert.SkipUnless(installed, "Optional FFmpeg and ffprobe pair not installed on the absolute PATH.");
        var token = TestContext.Current.CancellationToken;
        await using var original = File.OpenRead(path);
        Assert.Equal(352256, original.Length);
        Assert.Equal("a1eddbb35db73b364d6d02d5201bebab83243253590e9a06d2afdb049c278f68",
            Convert.ToHexString(await SHA256.HashDataAsync(original, token)).ToLowerInvariant());
        await using (var decoder = await new PsmfMediaDecoderProvider().TryOpenAsync(new MediaDecoderInput(path, "shaba.pmf"), token))
        {
            Assert.NotNull(decoder);
            var picture = Assert.IsType<VideoFrame>(await decoder.ReadVideoAsync(token));
            Assert.True(picture.Image.Width > 0);
            Assert.True(picture.Image.Height > 0);
            Assert.Equal(TimeSpan.FromSeconds(1), picture.Timestamp);
            var first = new float[2 * 997];
            var firstRead = await decoder.ReadAudioAsync(first, token);
            Assert.Equal(0, firstRead.StartFrame);
            Assert.Equal(997, firstRead.FrameCount);
            Assert.Equal(AudioOrigin, firstRead.Timestamp);
            Assert.Contains(first, value => value != 0);
            var firstHash = SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(first.AsSpan()));

            await decoder.SeekAsync(new DecodedMediaSeekRequest(decoder.Description.TimelineOrigin, decoder.Selection), token);
            var replay = new float[first.Length];
            var replayRead = await decoder.ReadAudioAsync(replay, token);

            Assert.Equal(firstRead, replayRead);
            Assert.Equal(firstHash, SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(replay.AsSpan())));
        }
        original.Position = 0;
        Assert.Equal("a1eddbb35db73b364d6d02d5201bebab83243253590e9a06d2afdb049c278f68",
            Convert.ToHexString(await SHA256.HashDataAsync(original, token)).ToLowerInvariant());
    }

    /// <summary>The literal first private PES timestamp converted by exact integer division from 90 kHz to native ticks.</summary>
    private static TimeSpan AudioOrigin => TimeSpan.FromTicks(85_820L * TimeSpan.TicksPerSecond / 90_000);

    /// <summary>Computes the independent literal fixture's two timestamp segments without accumulating separate rounded durations.</summary>
    /// <param name="frame">The complete original PCM frame index, including the end position.</param>
    /// <returns>The exact rational timestamp established by the two independently authored packet anchors.</returns>
    private static TimeSpan SourceTime(long frame)
    {
        var originalPts = frame < 2048 ? 85_820L : 90_000L;
        var anchorFrame = frame < 2048 ? 0L : 2048L;
        return TimeSpan.FromTicks(checked((long)(((Int128)originalPts * 44_100 +
            (frame - anchorFrame) * 90_000) * TimeSpan.TicksPerSecond / (90_000L * 44_100))));
    }

    /// <summary>Adapts the existing borrowed-picture fixture to the actual PSMF H.264 occurrence without introducing another frame implementation.</summary>
    /// <returns>A selected four-picture child whose original presentation begins at one second.</returns>
    private static PssPlaybackTestDecoder Video()
    {
        var video = new PssPlaybackTestDecoder(TimeSpan.FromSeconds(1)) { FrameDuration = TimeSpan.FromMilliseconds(15) };
        video.Description = video.Description with
        {
            Tracks = [video.Description.Tracks[0] with { Codec = "h264" }], Duration = TimeSpan.FromMilliseconds(60)
        };
        return video;
    }

    /// <summary>Substitutes only external component decoding while preserving the actual provider, parser, preparation, clock, and retirement code.</summary>
    /// <param name="video">The exact separate H.264 child.</param>
    /// <param name="audio">The exact zero-origin ATRAC child.</param>
    /// <returns>The application provider with no substituted ownership or timing framework.</returns>
    private static PsmfMediaDecoderProvider Provider(PssPlaybackTestDecoder video, PsmfPlaybackTestDecoder audio) =>
        new((_, kind, _) => ValueTask.FromResult<IDecodedMediaDecoder?>(kind == DecodedMediaKind.Video ? video : audio));

    /// <summary>Authors two complete literal ATRAC units and their independent packet anchors, retaining the original presentation window separately.</summary>
    /// <param name="clock">Whether the private packets carry their original PTS fields.</param>
    /// <returns>A small original revision-0012 source with no guessed codec delay, head trim, or tail trim.</returns>
    private static byte[] ProgramStream(bool clock = true)
    {
        var frame = PsmfTimingTestData.Frame();
        var bytes = PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xE0), PsmfPlaybackTestData.Declaration(0xBD)],
            PsmfPlaybackTestData.Video(),
            PsmfTimingTestData.Packet(frame, flags: clock ? (byte)2 : (byte)0,
                fields: clock ? PsmfTimingTestData.Timestamp(85_820, 2) : [], privateHeader: 0),
            PsmfTimingTestData.Packet(frame, flags: clock ? (byte)2 : (byte)0,
                fields: clock ? PsmfTimingTestData.Timestamp(90_000, 2) : [], privateHeader: 0));
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x54), 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x56), 90_000);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x5A), 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x5C), 99_000);
        return bytes;
    }
}
