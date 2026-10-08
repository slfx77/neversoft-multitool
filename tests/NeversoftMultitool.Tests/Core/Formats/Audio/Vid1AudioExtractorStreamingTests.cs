using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Pins metadata, language separation and synchronous backpressure without requiring an external decoder.</summary>
public sealed class Vid1AudioExtractorStreamingTests
{
    /// <summary>Metadata scans validate all tracks while reading no compressed audio and handling short source reads.</summary>
    [Fact]
    public void ProbePreservesAllLanguageMetadataWithoutReadingAudioPayloads()
    {
        var data = Fixture();
        using var input = new Vid1AudioStreamingInput(data, PayloadOffsets(data), 1) { RejectPayloads = true };
        Assert.True(Vid1AudioExtractor.TryProbeTracks(input, out var probes, out var error,
            TestContext.Current.CancellationToken), error);
        Assert.Equal(3, probes.Count);
        for (var track = 0; track < probes.Count; track++)
        {
            Assert.Equal(new Vid1AudioExtractor.Vid1AudioProbeResult("VID1 Vorbis", 32000 + track * 1000,
                track + 1, 4096, track, 3), probes[track]);
            Assert.Equal(4096d / (32000 + track * 1000), probes[track].DurationSeconds);
        }

        Assert.Equal(probes, Vid1AudioExtractor.ProbeTracks(data));
        Assert.Empty(input.TouchedPayloads);
        Assert.InRange(input.MaximumRequested, 1, 4096);
        Assert.False(input.IsDisposed);
    }

    /// <summary>Every original language keeps its packet bytes, page sequence, final granule and output name.</summary>
    /// <param name="trackIndex">The selected original language ordinal.</param>
    /// <param name="samples">The declared sample count, or zero for the original ordinal-granule fallback.</param>
    [Theory]
    [InlineData(0, 4096)]
    [InlineData(1, 4096)]
    [InlineData(2, 4096)]
    [InlineData(2, 0)]
    public void OggPreservesPacketsAndPagePolicy(int trackIndex, int samples)
    {
        var data = Fixture(samples);
        Assert.True(Vid1AudioExtractor.TryParseVid1(data, out var tracks, out var error), error);
        using var input = new Vid1AudioStreamingInput(data, PayloadOffsets(data));
        using var output = new MemoryStream();
        Assert.True(Vid1AudioExtractor.TryWriteOggStream(input, trackIndex, output, out error,
            TestContext.Current.CancellationToken), error);
        var bytes = output.ToArray();
        var offset = 0;
        for (var page = 0; page < 6; page++)
        {
            Assert.Equal("OggS"u8.ToArray(), bytes.AsSpan(offset, 4).ToArray());
            var expectedFlags = 0;
            if (page == 0)
            {
                expectedFlags = 2;
            }
            else if (page == 5)
            {
                expectedFlags = 4;
            }

            Assert.Equal(expectedFlags, bytes[offset + 5]);
            Assert.Equal(0x31564944u + (uint)trackIndex,
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 14)));
            Assert.Equal((uint)page, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 18)));
            ulong[] granules = samples == 0 ? [0, 0, 0, 1, 2, 3] : [0, 0, 0, 1365, 2731, 4096];
            Assert.Equal(granules[page], BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset + 6)));
            var segments = bytes[offset + 26];
            var payloadLength = 0;
            for (var segment = 0; segment < segments; segment++)
            {
                payloadLength += bytes[offset + 27 + segment];
            }

            var payload = bytes.AsSpan(offset + 27 + segments, payloadLength).ToArray();
            if (page == 0)
            {
                Assert.Equal(tracks[trackIndex].IdPacket, payload);
            }
            else if (page == 2)
            {
                Assert.Equal(tracks[trackIndex].SetupPacket, payload);
            }
            else if (page >= 3)
            {
                Assert.Equal(new byte[] { 0x60, (byte)(0x10 + trackIndex), 0x22, 0x33 }, payload);
                Assert.Equal(tracks[trackIndex].AudioPackets[page - 3], payload);
            }

            offset += 27 + segments + payloadLength;
        }

        Assert.Equal(bytes.Length, offset);
        Assert.Equal(3, input.TouchedPayloads.Count);
        Assert.False(input.IsDisposed);
        Assert.True(output.CanWrite);
        Assert.Equal(trackIndex == 0 ? "movie.wav" : $"movie_track{trackIndex}.wav",
            Vid1AudioExtractor.GetTrackFileName("movie", trackIndex));
    }

    /// <summary>A blocked first audio page prevents future payload reads; cancellation then stops the next packet.</summary>
    [Fact]
    public async Task BlockedPageDoesNotReadAheadAndCancellationStopsTheNextPayload()
    {
        var data = Fixture();
        var offsets = PayloadOffsets(data);
        using var input = new Vid1AudioStreamingInput(data, offsets);
        using var cancellation = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var output = new Vid1AudioStreamingOutput(bytes =>
        {
            if (bytes.Length >= 27 && bytes.AsSpan(0, 4).SequenceEqual("OggS"u8) &&
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(18)) == 3)
            {
                entered.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("Test sink was not released.");
                }
            }
        });
        var work = Task.Run(() =>
        {
            var success = Vid1AudioExtractor.TryWriteOggStream(input, 1, output, out var error, cancellation.Token);
            return (success, error);
        });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(new[] { offsets[1] }, input.TouchedPayloads);
            await cancellation.CancelAsync();
            Assert.Equal(new[] { offsets[1] }, input.TouchedPayloads);
            release.Set();
            var result = await work;
            Assert.False(result.success);
            Assert.Equal("Cancelled", result.error);
            Assert.Equal(new[] { offsets[1] }, input.TouchedPayloads);
            Assert.False(input.IsDisposed);
            Assert.False(output.IsDisposed);
        }
        finally
        {
            release.Set();
            await work;
        }
    }

    /// <summary>Source failure is reported while preserving stream ownership and avoiding later payload reads.</summary>
    [Fact]
    public void PayloadReadFailureDoesNotBecomeSuccessfulOgg()
    {
        var data = Fixture();
        using var input = new Vid1AudioStreamingInput(data, PayloadOffsets(data)) { FailOnPayload = true };
        using var output = new MemoryStream();
        Assert.False(Vid1AudioExtractor.TryWriteOggStream(input, 0, output, out var error,
            TestContext.Current.CancellationToken));
        Assert.Equal("Observed source failure.", error);
        Assert.Single(input.TouchedPayloads);
        Assert.True(output.Length > 0);
        Assert.False(input.IsDisposed);
        Assert.True(output.CanWrite);
    }

    /// <summary>A malformed other language is still rejected before any selected-track Ogg page is published.</summary>
    [Fact]
    public void MalformedUnselectedLanguageRemainsAContainerFailure()
    {
        var data = Fixture();
        var offsets = PayloadOffsets(data);
        data[offsets[^1] - 1] = 0xFF;
        using var input = new MemoryStream(data, writable: false);
        Assert.False(Vid1AudioExtractor.TryProbeTracks(input, out var probes, out var error,
            TestContext.Current.CancellationToken));
        Assert.Empty(probes);
        Assert.Equal("VID1 audio packet header is invalid", error);
        using var output = new MemoryStream();
        Assert.False(Vid1AudioExtractor.TryWriteOggStream(input, 0, output, out error,
            TestContext.Current.CancellationToken));
        Assert.Equal("VID1 audio packet header is invalid", error);
        Assert.Equal(0, output.Length);
    }

    /// <summary>Both public cancellation overloads stop before source access, ffmpeg discovery or destination creation.</summary>
    [Fact]
    public void PrecancelPreservesDestinationAndReportsCancelled()
    {
        var output = Path.Combine(Path.GetTempPath(), "Vid1Canceled-" + Guid.NewGuid().ToString("N"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var pathResult = Vid1AudioExtractor.ConvertToWav("does-not-exist.vid", output, null, cancellation.Token);
        var bytesResult = Vid1AudioExtractor.ConvertToWav([], "movie", output, null, cancellation.Token);
        Assert.False(pathResult.Success);
        Assert.False(bytesResult.Success);
        Assert.Equal("Cancelled", pathResult.ErrorMessage);
        Assert.Equal("Cancelled", bytesResult.ErrorMessage);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Repeats a real synthetic FRAM layout so each of three languages has three independent packets.</summary>
    /// <param name="samples">The unchanged declared total sample count per language.</param>
    /// <returns>A small container with independently distinguishable language payloads.</returns>
    private static byte[] Fixture(int samples = 4096)
    {
        var data = Vid1TestBuilder.CreateMultiTrackVid1(3, track => 32000 + track * 1000,
            track => track + 1, _ => samples);
        var frameOffset = data.AsSpan().IndexOf("FRAM"u8);
        var frame = data.AsSpan(frameOffset).ToArray();
        return [.. data, .. frame, .. frame];
    }

    /// <summary>Locates the fixture's literal four-byte payloads independently of the parser under test.</summary>
    /// <param name="data">The synthetic container.</param>
    /// <returns>One payload start per AUDD block in frame and language order.</returns>
    private static int[] PayloadOffsets(byte[] data)
    {
        var result = new List<int>();
        for (var offset = 0; offset <= data.Length - 4; offset++)
        {
            if (data.AsSpan(offset, 4).SequenceEqual("AUDD"u8))
            {
                result.Add(offset + 0x15);
            }
        }

        return result.ToArray();
    }
}
