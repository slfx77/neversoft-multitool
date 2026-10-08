using System.Buffers.Binary;
using System.Collections.Concurrent;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Pins STR conversion compatibility and bounded source access without launching an encoder.</summary>
public sealed class StrConverterStreamingTests
{
    private const int SectorBytes = 2336;
    private const int FrameBytes = 16 * 16 * 3;
    private static readonly double[] CompleteProgress = [0.25, 0.5, 0.75, 1.0];
    private static readonly string[] ChannelNames = ["ch02.wav", "ch07.wav"];

    /// <summary>Probing preserves legacy metadata while borrowing the stream and reading only sector headers.</summary>
    /// <param name="riff">Whether input includes the raw-sector RIFF/CDXA wrapper.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProbeMatchesLegacyMetadataWithoutReadingFramePayloads(bool riff)
    {
        var normalized = StrStreamTestFixture.Join(Video(100, 0), StrStreamTestFixture.Audio(1), Video(101, 128));
        var data = riff ? StrStreamTestFixture.Riff(normalized) : normalized;
        using var input = new StrObservedStream(data) { HeadersOnly = !riff, MaximumRead = 3 };
        var first = StrDemuxer.EnumerateFrames(data).First();

        var result = StrConverter.Probe(input);

        Assert.NotNull(result);
        Assert.Equal(first.Width, result.Width);
        Assert.Equal(first.Height, result.Height);
        Assert.Equal(StrDemuxer.CountFrames(data), result.FrameCount);
        Assert.Equal(StrDemuxer.HasAudio(data), result.HasAudio);
        Assert.Equal(data.LongLength, result.FileSize);
        Assert.Equal(15.0, result.FrameRate);
        Assert.NotEqual(StrDemuxer.GetFrameRate(data), result.FrameRate);
        Assert.InRange(input.MaximumRequest, 1, 40);
        Assert.InRange(input.BytesRead, 1, data.LongLength - 1);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Invalid layouts and incomplete frame groups return no probe result without taking source ownership.</summary>
    [Fact]
    public void ProbeRejectsInvalidAndIncompleteInputsWithoutDisposingThem()
    {
        using var invalid = new StrObservedStream(new byte[128]);
        using var incomplete = new StrObservedStream(StrStreamTestFixture.Video(0, count: 2)) { HeadersOnly = true };

        Assert.Null(StrConverter.Probe(invalid));
        Assert.Null(StrConverter.Probe(incomplete));

        Assert.False(invalid.WasDisposed);
        Assert.False(incomplete.WasDisposed);
        Assert.InRange(incomplete.MaximumRequest, 1, 40);
    }

    /// <summary>Streaming retains materialized-frame RGB, first-frame dimensions, progress and malformed-frame black substitution.</summary>
    /// <param name="riff">Whether input uses RIFF/CDXA sectors.</param>
    /// <param name="corrupt">Whether the third frame has an unsupported MDEC version requiring black substitution.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PipeFramesPreservesLegacyPixelsProgressAndDecodeFailurePolicy(bool riff, bool corrupt)
    {
        var normalized = StrStreamTestFixture.Join(Video(0, 0), Video(1, 128, headerWidth: 32),
            Video(2, 0, corrupt: corrupt), Video(3, 128));
        var data = riff ? StrStreamTestFixture.Riff(normalized) : normalized;
        var legacyFrames = StrDemuxer.EnumerateFrames(data).ToArray();
        var expected = legacyFrames.SelectMany((frame, index) => corrupt && index == 2
            ? new byte[FrameBytes]
            : MdecDecoder.DecodeFrame(frame.Data, legacyFrames[0].Width, legacyFrames[0].Height,
                cancellationToken: TestContext.Current.CancellationToken)).ToArray();
        if (corrupt)
        {
            Assert.Throws<InvalidDataException>(() => MdecDecoder.DecodeFrame(legacyFrames[2].Data, 16, 16,
                cancellationToken: TestContext.Current.CancellationToken));
        }

        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);
        var metadata = reader.Scan(cancellationToken: TestContext.Current.CancellationToken);
        using var sink = new MemoryStream();
        var progress = new List<double>();

        StrConverter.PipeFrames(sink, reader, metadata, new InlineProgress(progress.Add),
            cancellationToken: TestContext.Current.CancellationToken, out var cancelled, out var blackFrames);

        Assert.False(cancelled);
        Assert.Equal(corrupt ? 1 : 0, blackFrames);
        Assert.Equal(expected, sink.ToArray());
        Assert.Equal(4 * FrameBytes, sink.Length);
        Assert.All(expected.Take(FrameBytes), value => Assert.Equal((byte)128, value));
        Assert.All(expected.Skip(FrameBytes).Take(FrameBytes), value => Assert.Equal((byte)160, value));
        Assert.All(expected.Skip(2 * FrameBytes).Take(FrameBytes), value => Assert.Equal(corrupt ? (byte)0 : (byte)128, value));
        Assert.All(expected.Skip(3 * FrameBytes), value => Assert.Equal((byte)160, value));
        Assert.Equal(CompleteProgress, progress);
        Assert.InRange(input.MaximumRequest, 1, SectorBytes);
        Assert.False(input.WasDisposed);
        Assert.True(sink.CanWrite);
    }

    /// <summary>A blocked encoder write retains only the current payload, and cancellation prevents reading the next one.</summary>
    [Fact]
    public async Task BlockedSinkDoesNotReadAheadAndCancellationStopsNextPayload()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var input = new StrObservedStream(StrStreamTestFixture.Join(Video(0, 0), Video(1, 128), Video(2, 0)));
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: token);
        var metadata = reader.Scan(cancellationToken: token);
        var payloadSectors = new ConcurrentQueue<long>();
        input.AfterRead = () =>
        {
            if (input.Position % SectorBytes > 40)
            {
                payloadSectors.Enqueue((input.Position - 1) / SectorBytes);
            }
        };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var sink = new ObservingSink(() =>
        {
            entered.TrySetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), token));
        });
        var progress = new List<double>();
        var execution = Task.Run(() =>
        {
            StrConverter.PipeFrames(sink, reader, metadata, new InlineProgress(progress.Add),
                cancellationToken: cancellation.Token, out var cancelled, out var blackFrames);
            return (Cancelled: cancelled, BlackFrames: blackFrames);
        }, cancellationToken: token);

        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken: token);
            Assert.Equal(0, Assert.Single(payloadSectors));
            var readWhileBlocked = input.BytesRead;
            await cancellation.CancelAsync();
            Assert.Equal(readWhileBlocked, input.BytesRead);
            Assert.Empty(progress);
            release.Set();

            var result = await execution.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken: token);

            Assert.True(result.Cancelled);
            Assert.Equal(0, result.BlackFrames);
            Assert.Equal(0, Assert.Single(payloadSectors));
            Assert.Equal(FrameBytes, sink.Length);
            Assert.Equal(1.0 / 3.0, Assert.Single(progress));
            Assert.InRange(input.MaximumRequest, 1, SectorBytes);
            Assert.False(input.WasDisposed);
            Assert.True(sink.CanWrite);
        }
        finally
        {
            release.Set();
            await execution.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken: token);
        }
    }

    /// <summary>Cancellation before piping performs no new source read, sink write or progress publication.</summary>
    [Fact]
    public void PreCanceledPipeDoesNotReadOrWrite()
    {
        using var input = new StrObservedStream(Video(0, 0));
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);
        var metadata = reader.Scan(cancellationToken: TestContext.Current.CancellationToken);
        var previousReads = input.BytesRead;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var sink = new MemoryStream();
        var progress = new List<double>();

        StrConverter.PipeFrames(sink, reader, metadata, new InlineProgress(progress.Add),
            cancellationToken: cancellation.Token, out var cancelled, out var blackFrames);

        Assert.True(cancelled);
        Assert.Equal(0, blackFrames);
        Assert.Equal(previousReads, input.BytesRead);
        Assert.Equal(0, sink.Length);
        Assert.Empty(progress);
        Assert.False(input.WasDisposed);
        Assert.True(sink.CanWrite);
    }

    /// <summary>Interrupted source reads stop before pixels or progress; source I/O failure propagates without black substitution.</summary>
    /// <param name="ioFailure">Whether the first payload read throws instead of canceling the job token.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedPayloadReadDoesNotBecomeDecodedOutput(bool ioFailure)
    {
        using var input = new StrObservedStream(StrStreamTestFixture.Join(Video(0, 0), Video(1, 128))) { MaximumRead = 7 };
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);
        var metadata = reader.Scan(cancellationToken: TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var failure = new IOException("Synthetic STR source read failure.");
        input.AfterRead = () =>
        {
            if (input.Position % SectorBytes > 40)
            {
                if (ioFailure)
                {
                    throw failure;
                }

                cancellation.Cancel();
            }
        };
        using var sink = new MemoryStream();
        var progress = new List<double>();
        var cancelled = false;
        var blackFrames = 0;
        if (ioFailure)
        {
            var error = Assert.Throws<IOException>(() => StrConverter.PipeFrames(sink, reader, metadata,
                new InlineProgress(progress.Add), cancellationToken: cancellation.Token, out cancelled, out blackFrames));
            Assert.Same(failure, error);
        }
        else
        {
            StrConverter.PipeFrames(sink, reader, metadata, new InlineProgress(progress.Add),
                cancellationToken: cancellation.Token, out cancelled, out blackFrames);
        }

        Assert.Equal(!ioFailure, cancelled);
        Assert.Equal(0, blackFrames);
        Assert.Equal(47, input.Position);
        Assert.Equal(0, sink.Length);
        Assert.Empty(progress);
        Assert.False(input.WasDisposed);
        Assert.True(sink.CanWrite);
    }

    /// <summary>Streaming XA extraction preserves every channel's WAV bytes and chooses the lowest channel as before.</summary>
    [Fact]
    public void PrepareAudioPreservesChannelSelectionAndWavBytes()
    {
        var data = StrDecodedMediaTestFixture.Video(frameCount: 2);
        data[SectorBytes + 1] = data[SectorBytes + 5] = 7;
        data[11 * SectorBytes + 1] = data[11 * SectorBytes + 5] = 2;
        using var directory = new VideoConversionTestDirectory();
        var legacyScratch = Path.Combine(directory.Path, "legacy");
        var streamingScratch = Path.Combine(directory.Path, "streaming");
        using var input = new StrObservedStream(data) { MaximumRead = 7 };
        var reader = new StrStreamReader(input, posterProfile: false,
            cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            Directory.CreateDirectory(legacyScratch);
            var legacy = XaDecoder.ConvertToWav(StrDemuxer.ExtractAudioSectors(data), "audio", legacyScratch);
            Assert.True(legacy.Success);

            var path = StrConverter.PrepareAudio(reader, streamingScratch,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(Path.Combine(streamingScratch, "audio", "ch02.wav"), path);
            Assert.Equal(ChannelNames, Directory.GetFiles(Path.Combine(streamingScratch, "audio"), "*.wav")
                .Select(Path.GetFileName).Order(StringComparer.Ordinal));
            foreach (var channel in ChannelNames)
            {
                Assert.Equal(File.ReadAllBytes(Path.Combine(legacyScratch, "audio", channel)),
                    File.ReadAllBytes(Path.Combine(streamingScratch, "audio", channel)));
            }

            Assert.InRange(input.MaximumRequest, 1, SectorBytes);
            Assert.False(input.WasDisposed);
            Assert.Equal(100, reader.ReadNextFrame(cancellationToken: TestContext.Current.CancellationToken)!.FrameNumber);
        }
        finally
        {
            DeleteOwnedDirectory(legacyScratch, directory.Path);
            DeleteOwnedDirectory(streamingScratch, directory.Path);
        }
    }

    /// <summary>Encodes one valid constant-color frame while allowing an independent declared width or invalid version.</summary>
    private static byte[] Video(uint number, int lumaDc, ushort headerWidth = 16, bool corrupt = false)
    {
        var sector = StrStreamTestFixture.Video(number, value: 0, width: headerWidth);
        var payload = StrPosterFixture.Frame(lumaDc);
        if (corrupt)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6), 3);
        }

        payload.CopyTo(sector, 40);
        return sector;
    }

    /// <summary>Deletes only an exact test-owned descendant after resolving containment within its TestOutput scope.</summary>
    private static void DeleteOwnedDirectory(string directory, string owner)
    {
        var target = Path.GetFullPath(directory);
        var prefix = Path.GetFullPath(owner) + Path.DirectorySeparatorChar;
        Assert.StartsWith(prefix, target, StringComparison.OrdinalIgnoreCase);
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
    }

    /// <summary>Reports progress synchronously so tests observe the exact completed-write boundary.</summary>
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        /// <inheritdoc />
        public void Report(double value)
        {
            report(value);
        }
    }

    /// <summary>Pauses encoder writes without changing the production source or decoder.</summary>
    private sealed class ObservingSink(Action beforeWrite) : MemoryStream
    {
        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            beforeWrite();
            base.Write(buffer, offset, count);
        }

        /// <inheritdoc />
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            beforeWrite();
            base.Write(buffer);
        }
    }
}
