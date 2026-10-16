// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Caching;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises actual original-clock mapping, replay and compressed-stage ownership with independent numbered PCM.</summary>
public sealed class PsmfAudioDecoderTests
{
    /// <summary>Original PTS gaps affect timestamps without dropping, padding, trimming or replacing decoded samples.</summary>
    /// <returns>Completion after the actual adopted preparation has retired.</returns>
    [Fact]
    public async Task ReadsPreserveCompleteSourceOriginGapAndCallerStorage()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096);
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        var samples = Enumerable.Repeat(float.NaN, 8192).ToArray();

        Assert.Same(fixture.Track, Assert.Single(decoder.Description.Tracks));
        Assert.Equal(new DecodedMediaTrackSelection(null, "psmf-private:0x00"), decoder.Selection);
        Assert.Equal(TimeSpan.FromTicks(9_535_555), decoder.Description.TimelineOrigin);
        Assert.Equal(TimeSpan.FromTicks(10_928_844), decoder.Description.Duration);
        Assert.Equal(DecodedMediaSeekKind.Replay, decoder.Description.SeekKind);
        Assert.Null(await decoder.ReadVideoAsync(token));
        Assert.Empty(child.Reads);

        var first = await decoder.ReadAudioAsync(samples, token);

        Assert.Equal(new DecodedAudioReadResult(0, 2048, TimeSpan.FromTicks(9_535_555)), first);
        Assert.Equal([0f, 1f, 2f, 3f], samples[..4]);
        Assert.Equal([4094f, 4095f], samples[4094..4096]);
        Assert.All(samples[4096..], value => Assert.True(float.IsNaN(value)));

        var second = await decoder.ReadAudioAsync(samples, token);

        Assert.Equal(new DecodedAudioReadResult(2048, 2048, TimeSpan.FromSeconds(2)), second);
        Assert.Equal([4096f, 4097f, 4098f, 4099f], samples[..4]);
        Assert.Equal([8190f, 8191f], samples[4094..4096]);
        Assert.Equal([(0L, 4096), (2048L, 4096)], child.Reads);
    }

    /// <summary>Independent child short reads remain contiguous and stop exactly at a source-clock anchor.</summary>
    /// <returns>Completion after all original frames and the actual stage have retired.</returns>
    [Fact]
    public async Task ShortReadsRetainEveryFrameAcrossClockBoundaries()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096) { MaximumReadFrames = 37 };
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        var samples = new float[200];
        long frame = 0;
        var anchorObserved = false;
        while (frame < 4096)
        {
            var read = await decoder.ReadAudioAsync(samples, token);
            Assert.Equal(frame, read.StartFrame);
            Assert.InRange(read.FrameCount, 1, 37);
            if (frame < 2048)
            {
                Assert.True(frame + read.FrameCount <= 2048);
            }
            if (frame == 2048)
            {
                anchorObserved = true;
                Assert.Equal(TimeSpan.FromSeconds(2), read.Timestamp);
            }
            for (var index = 0; index < read.FrameCount * 2; index++)
            {
                Assert.Equal((float)(frame * 2 + index), samples[index]);
            }
            frame += read.FrameCount;
        }
        Assert.True(anchorObserved);
        Assert.Equal(4096, child.NextFrame);
    }

    /// <summary>The declared original extent clips a longer child without requesting or hiding extra decoded samples.</summary>
    /// <returns>Completion after a stable original endpoint has been observed twice.</returns>
    [Fact]
    public async Task DeclaredExtentReturnsMappedEofWithoutAnotherChildRead()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4196);
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        var samples = new float[16_384];
        await decoder.ReadAudioAsync(samples, token);
        await decoder.ReadAudioAsync(samples, token);

        var eof = await decoder.ReadAudioAsync(samples, token);

        Assert.Equal(new DecodedAudioReadResult(4096, 0, TimeSpan.FromTicks(20_464_399)), eof);
        Assert.Equal(eof, await decoder.ReadAudioAsync(samples, token));
        Assert.Equal(2, child.Reads.Count);
        Assert.Equal(4096, child.NextFrame);
    }

    /// <summary>Malformed cursor and count results fail closed until a complete successful reset.</summary>
    /// <param name="malformation">The independent child contract violation.</param>
    /// <returns>Completion after the invalid cursor is recovered through actual replay.</returns>
    [Theory]
    [InlineData("start")]
    [InlineData("negative")]
    [InlineData("oversized")]
    [InlineData("eof")]
    public async Task MalformedChildRangesRequireSuccessfulSeek(string malformation)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096)
        {
            Read = (samples, _) => ValueTask.FromResult(new DecodedAudioReadResult(
                malformation == "start" ? 1 : 0,
                malformation switch { "negative" => -1, "oversized" => samples.Length / 2 + 1, "eof" => 0, _ => 1 },
                TimeSpan.Zero))
        };
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await decoder.ReadAudioAsync(new float[20], token));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadAudioAsync(new float[20], token));
        Assert.Single(child.Reads);
        child.Read = null;
        await decoder.SeekAsync(new DecodedMediaSeekRequest(decoder.Description.TimelineOrigin, decoder.Selection), token);

        Assert.Equal(0, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
    }

    /// <summary>A child that ends after valid samples still fails instead of inventing the remaining original soundtrack.</summary>
    /// <returns>Completion after the actual premature EOF has been rejected.</returns>
    [Fact]
    public async Task EarlyEofAfterValidSamplesIsAnError()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(31);
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        Assert.Equal(31, (await decoder.ReadAudioAsync(new float[100], token)).FrameCount);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await decoder.ReadAudioAsync(new float[100], token));

        Assert.Equal(31, child.NextFrame);
    }

    /// <summary>Construction declines inconsistent original and converted inventories while leaving both owners with the caller.</summary>
    /// <param name="contradiction">The independent source or child inventory inconsistency.</param>
    /// <returns>Completion after the still caller-owned stage is explicitly retired.</returns>
    [Theory]
    [InlineData("original-id")]
    [InlineData("native-id")]
    [InlineData("original-format")]
    [InlineData("codec")]
    [InlineData("unsupported")]
    [InlineData("selection")]
    [InlineData("video")]
    [InlineData("multiple")]
    public async Task ConstructorFailureDoesNotAdoptEitherOwner(string contradiction)
    {
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096);
        var original = fixture.Track;
        var converted = child.Description.Tracks[0];
        switch (contradiction)
        {
            case "original-id": original = original with { Id = "oma-audio" }; break;
            case "native-id": original = original with { NativeId = "0x01" }; break;
            case "original-format": original = original with { Audio = new DecodedAudioFormat(48_000, 2) }; break;
            case "codec": converted = converted with { Codec = "pcm_f32le" }; break;
            case "unsupported": converted = converted with { IsSupported = false }; break;
            case "selection": child.Selection = new DecodedMediaTrackSelection(null, "different-audio"); break;
            case "video": converted = converted with { Kind = DecodedMediaKind.Video }; break;
            case "multiple":
                child.Description = child.Description with { Tracks = [converted, converted with { Id = "another" }] };
                break;
        }
        if (contradiction != "multiple")
        {
            child.Description = child.Description with { Tracks = [converted] };
        }

        Assert.Throws<ArgumentException>(() => new PsmfAudioDecoder(child, fixture.Clock, original, preparation));

        Assert.Equal(0, child.DisposeAttempts);
        Assert.True(File.Exists(preparation.PreparedPath));
        Assert.Empty(child.Reads);
        Assert.Empty(child.Seeks);
    }

    /// <summary>Replay resets to converted frame zero and discards every prefix frame through fixed 4096-frame windows.</summary>
    /// <returns>Completion after the first untrimmed frame following replay has been verified.</returns>
    [Fact]
    public async Task SeekReplaysWholePrefixInBoundedWindowsUsingChildOrigin()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path, 5);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(10_240);
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);

        var actual = await decoder.SeekAsync(new DecodedMediaSeekRequest(fixture.Clock.Timestamp(9000), decoder.Selection), token);

        Assert.Equal(new DecodedMediaPosition(fixture.Clock.Timestamp(9000), decoder.Selection), actual);
        Assert.Equal(new DecodedMediaSeekRequest(TimeSpan.FromSeconds(7), new DecodedMediaTrackSelection(null, "oma-audio")),
            Assert.Single(child.Seeks));
        Assert.Equal([(0L, 8192), (4096L, 8192), (8192L, 1616)], child.Reads);
        var samples = new float[6];
        Assert.Equal(9000, (await decoder.ReadAudioAsync(samples, token)).StartFrame);
        Assert.Equal([18_000f, 18_001f, 18_002f, 18_003f, 18_004f, 18_005f], samples);
    }

    /// <summary>Requests in a source gap select the next real sample; requests outside the extent clamp to its complete endpoints.</summary>
    /// <returns>Completion after both actual endpoint positions have been independently observed.</returns>
    [Fact]
    public async Task SeekMapsPositiveGapAndClampsOriginalExtent()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096);
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);

        Assert.Equal(TimeSpan.FromSeconds(2), (await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.FromSeconds(1.5), decoder.Selection), token)).Position);
        Assert.Equal(2048, child.NextFrame);
        Assert.Equal(decoder.Description.TimelineOrigin, (await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.MinValue, decoder.Selection), token)).Position);
        Assert.Equal(0, child.NextFrame);
        Assert.Equal(TimeSpan.FromTicks(20_464_399), (await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.MaxValue, decoder.Selection), token)).Position);
        Assert.Equal(4096, child.NextFrame);
        Assert.Equal(0, (await decoder.ReadAudioAsync(new float[2], token)).FrameCount);
    }

    /// <summary>Unsupported selection and replay capability are checked before touching an otherwise readable cursor.</summary>
    /// <param name="seekable">Whether the child admits origin reset.</param>
    /// <returns>Completion after a valid original-order read proves the rejection did not move the child.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnsupportedSeekDoesNotTouchTheChild(bool seekable)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096);
        if (!seekable)
        {
            child.Description = child.Description with { SeekKind = DecodedMediaSeekKind.None };
        }
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        var selection = seekable ? new DecodedMediaTrackSelection(null, "oma-audio") : decoder.Selection;

        await Assert.ThrowsAsync<NotSupportedException>(async () => await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.FromSeconds(2), selection), token));

        Assert.Empty(child.Seeks);
        Assert.Equal(seekable ? DecodedMediaSeekKind.Replay : DecodedMediaSeekKind.None, decoder.Description.SeekKind);
        Assert.Equal(0, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
    }

    /// <summary>Failed resets and contradictory returned positions close reads until a later complete origin replay.</summary>
    /// <param name="failureKind">The independent child reset failure.</param>
    /// <returns>Completion after retry succeeds with the original source selection.</returns>
    [Theory]
    [InlineData("io")]
    [InlineData("position")]
    [InlineData("selection")]
    public async Task FailedSeekCanBeRetriedButCannotBeReadThrough(string failureKind)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096)
        {
            Seek = (request, _) =>
            {
                if (failureKind == "io")
                {
                    throw new IOException("Reset failed.");
                }
                var position = request.Position;
                var selection = request.Selection;
                if (failureKind == "position")
                {
                    position += TimeSpan.FromTicks(1);
                }
                if (failureKind == "selection")
                {
                    selection = new DecodedMediaTrackSelection(null, "wrong");
                }
                return ValueTask.FromResult(new DecodedMediaPosition(position, selection));
            }
        };
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        var request = new DecodedMediaSeekRequest(fixture.Clock.Timestamp(100), decoder.Selection);
        if (failureKind == "io")
        {
            await Assert.ThrowsAsync<IOException>(async () => await decoder.SeekAsync(request, token));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () => await decoder.SeekAsync(request, token));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadAudioAsync(new float[2], token));
        Assert.Empty(child.Reads);
        child.Seek = null;

        Assert.Equal(decoder.Selection, (await decoder.SeekAsync(request, token)).Selection);
        Assert.Equal(100, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
    }

    /// <summary>Cancellation waits for outstanding reset or replay work and leaves the adapter closed until an explicit retry.</summary>
    /// <param name="duringReplay">Whether cancellation occurs in a prefix read instead of the origin reset.</param>
    /// <returns>Completion after the pending child call has drained and a later successful replay has recovered the cursor.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledSeekDrainsChildBeforeReturningAndRequiresRetry(bool duringReplay)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (duringReplay)
        {
            child.Read = async (samples, _) =>
            {
                entered.SetResult();
                await release.Task;
                return await child.ReadPcm(samples, CancellationToken.None);
            };
        }
        else
        {
            child.Seek = async (request, _) =>
            {
                entered.SetResult();
                await release.Task;
                return new DecodedMediaPosition(request.Position, request.Selection);
            };
        }
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        using var cancellation = new CancellationTokenSource();
        var request = new DecodedMediaSeekRequest(fixture.Clock.Timestamp(100), decoder.Selection);
        Func<Task<DecodedMediaPosition>> beginSeek = async () => await decoder.SeekAsync(request, cancellation.Token);
        var pending = beginSeek();
        await entered.Task.WaitAsync(token);

        await cancellation.CancelAsync();
        Assert.False(pending.IsCompleted);
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await decoder.ReadAudioAsync(new float[2], token));
        child.Read = null;
        child.Seek = null;

        await decoder.SeekAsync(request, token);
        Assert.Equal(100, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
    }

    /// <summary>Rejected buffer geometry and already-canceled reads cannot consume original samples.</summary>
    /// <returns>Completion after a valid read confirms unchanged initial PCM.</returns>
    [Fact]
    public async Task InvalidBuffersAndPreCanceledReadLeaveTheCursorUntouched()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096);
        await using var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        await Assert.ThrowsAsync<ArgumentException>(async () => await decoder.ReadAudioAsync(Memory<float>.Empty, token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await decoder.ReadAudioAsync(new float[3], token));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await decoder.ReadAudioAsync(new float[2], cancellation.Token));

        Assert.Empty(child.Reads);
        Assert.Equal(0, (await decoder.ReadAudioAsync(new float[2], token)).StartFrame);
    }

    /// <summary>Complete external evidence and original clock changes invalidate analysis without consuming or seeking PCM.</summary>
    /// <returns>Completion after stable and deliberately changed identities have been compared.</returns>
    [Fact]
    public async Task AnalysisIdentityCombinesExternalEvidenceAndOriginalClockWithoutMovingSamples()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var first = Prepare(directory.Path);
        var changedClock = Prepare(directory.Path, secondTimestamp: 180001);
        await using var firstPreparation = first.Preparation;
        await using var changedPreparation = changedClock.Preparation;
        var child = new PsmfAudioTestDecoder(4096);
        await using var decoder = new PsmfAudioDecoder(child, first.Clock, first.Track, firstPreparation);
        var otherChild = new PsmfAudioTestDecoder(4096);
        await using var other = new PsmfAudioDecoder(otherChild, changedClock.Clock, changedClock.Track, changedPreparation);

        var identity = Assert.IsType<AudioWaveformCacheKey>(await decoder.GetAnalysisIdentityAsync(token));
        Assert.Empty(child.Reads);
        Assert.Empty(child.Seeks);
        Assert.NotEqual(identity, await other.GetAnalysisIdentityAsync(token));
        child.Identity = new AudioWaveformCacheKey([1, 2, 4]);
        Assert.NotEqual(identity, await decoder.GetAnalysisIdentityAsync(token));
        child.Identity = new AudioWaveformCacheKey([1, 2, 3]);
        await decoder.ReadAudioAsync(new float[20], token);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(first.Clock.Timestamp(100), decoder.Selection), token);
        Assert.Equal(identity, await decoder.GetAnalysisIdentityAsync(token));
        child.Identity = null;
        Assert.Null(await decoder.GetAnalysisIdentityAsync(token));
    }

    /// <summary>A failed child retirement retains the actual OMA and closes all new operations until ordered cleanup can retry.</summary>
    /// <returns>Completion after child and stage have retired exactly once successfully.</returns>
    [Fact]
    public async Task FailedChildRetirementRetainsStageAndRetriesBeforeItsRelease()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var failure = new IOException("The child is still draining.");
        var child = new PsmfAudioTestDecoder(4096)
        {
            Retire = attempt =>
            {
                Assert.True(File.Exists(preparation.PreparedPath));
                if (attempt == 1)
                {
                    throw failure;
                }
            }
        };
        var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);

        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(async () => await decoder.DisposeAsync()));
        Assert.True(File.Exists(preparation.PreparedPath));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.ReadAudioAsync(new float[2], token));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.ReadVideoAsync(token));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.GetAnalysisIdentityAsync(token));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.FromSeconds(2), decoder.Selection), token));

        await decoder.DisposeAsync();
        await decoder.DisposeAsync();

        Assert.Equal(2, child.DisposeAttempts);
        Assert.False(File.Exists(preparation.PreparedPath));
    }

    /// <summary>Real Windows sharing denial after child retirement retries only the remaining exact stage owner.</summary>
    /// <returns>Completion after releasing the actual deletion denial and retiring the remaining prerequisite.</returns>
    [Fact]
    public async Task FailedStageRetirementDoesNotRepeatSuccessfulChildRetirement()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var directory = new AudioConversionTestDirectory();
        var fixture = Prepare(directory.Path);
        await using var preparation = fixture.Preparation;
        var child = new PsmfAudioTestDecoder(4096);
        var decoder = new PsmfAudioDecoder(child, fixture.Clock, fixture.Track, preparation);
        using (var held = new FileStream(preparation.PreparedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<IOException>(async () => await decoder.DisposeAsync());
            Assert.Equal(1, child.DisposeAttempts);
            Assert.True(File.Exists(preparation.PreparedPath));
        }

        await decoder.DisposeAsync();
        await decoder.DisposeAsync();

        Assert.Equal(1, child.DisposeAttempts);
        Assert.False(File.Exists(preparation.PreparedPath));
    }

    /// <summary>Creates actual compressed preparations and clocks from literal independent PES, AU and PTS bytes.</summary>
    /// <param name="directory">The test-owned temporary directory for actual generated OMA files.</param>
    /// <param name="units">The complete authored ATRAC access-unit count.</param>
    /// <param name="secondTimestamp">The second original 90 kHz timestamp, preserving a deliberate positive source gap.</param>
    /// <returns>The actual preparation owner, qualified original clock and original supported occurrence.</returns>
    private static (PsmfPreparedAudio Preparation, PsmfAudioClock Clock, DecodedMediaTrack Track) Prepare(
        string directory, int units = 2, long secondTimestamp = 180000)
    {
        var packets = new byte[units][];
        for (var index = 0; index < units; index++)
        {
            if (index < 2)
            {
                var timestamp = index == 0 ? 85820 : secondTimestamp;
                packets[index] = PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(), flags: 2,
                    fields: PsmfTimingTestData.Timestamp(timestamp, 2), privateHeader: 0);
            }
            else
            {
                packets[index] = PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(), privateHeader: 0);
            }
        }
        using var source = new MemoryStream(PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xBD)], packets), writable: false);
        var preparation = Assert.IsType<PsmfPreparedAudio>(PsmfAudioExtractor.PrepareAudio(source, directory,
            TestContext.Current.CancellationToken));
        var clock = Assert.IsType<PsmfAudioClock>(PsmfAudioClock.TryRead(source, preparation.Metadata,
            TestContext.Current.CancellationToken));
        var track = new DecodedMediaTrack("psmf-private:0x00", DecodedMediaKind.Audio, "atrac3p", true,
            NativeId: "0x00", Label: "Original PSP soundtrack", Audio: new DecodedAudioFormat(44_100, 2));
        return (preparation, clock, track);
    }
}
