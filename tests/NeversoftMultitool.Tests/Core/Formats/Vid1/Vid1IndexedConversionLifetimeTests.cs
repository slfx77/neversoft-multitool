using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Pins indexed conversion cancellation, pipe failure boundaries and retained source ownership.</summary>
public sealed class Vid1IndexedConversionLifetimeTests
{
    private const int FrameBytes = 16 * 16 * 3;
    private static readonly byte[] StaleOutput = [0x53, 0x54, 0x41, 0x4C, 0x45];
    private static readonly byte[] ReplacementOutput = [0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70];

    /// <summary>Canceling after one completed encoder write preserves its bytes and prevents any further source reads.</summary>
    [Fact]
    public async Task CancellationAfterFirstWriteStopsSourceReadsWithOriginalToken()
    {
        using var input = new Vid1PosterTestStream(Vid1DecodedMediaTestFixture.IntraVideo(3)) { MaximumRead = 3 };
        var source = Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        long readsAtCancellation = -1;
        using var sink = new ObservedSink(afterWrite: () =>
        {
            readsAtCancellation = input.BytesRead;
            cancellation.Cancel();
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Vid1VideoConverter.PipeNativeFramesAsync(sink, source, frameLimit: 3, allowEarlyPipeClose: true,
                progress: null, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(cancellation.Token, sink.LastWriteToken);
        Assert.Equal(1, sink.WriteAttempts);
        Assert.Equal(FrameBytes, sink.Length);
        Assert.True(readsAtCancellation > 0);
        Assert.Equal(readsAtCancellation, input.BytesRead);
        Assert.False(input.WasDisposed);
        Assert.True(sink.CanWrite);
    }

    /// <summary>A source read failure after a completed frame remains an error even when an early encoder close is allowed.</summary>
    [Fact]
    public async Task SourceIoFailureIsNotMistakenForPermittedEarlyPipeClose()
    {
        using var input = new Vid1PosterTestStream(Vid1DecodedMediaTestFixture.IntraVideo(3)) { MaximumRead = 3 };
        var source = Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
        var failure = new IOException("Synthetic indexed VID1 source failure.");
        using var sink = new ObservedSink(afterWrite: () =>
        {
            input.BeforeRead = () => throw failure;
        });

        var error = await Assert.ThrowsAsync<IOException>(() =>
            Vid1VideoConverter.PipeNativeFramesAsync(sink, source, frameLimit: 3, allowEarlyPipeClose: true,
                progress: null, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(failure, error);
        Assert.Equal(1, sink.WriteAttempts);
        Assert.Equal(FrameBytes, sink.Length);
        Assert.False(input.WasDisposed);
        Assert.True(sink.CanWrite);
    }

    /// <summary>Only an explicitly permitted encoder pipe close suppresses the exact exception raised by a sink write.</summary>
    /// <param name="allowEarlyPipeClose">Whether the encoder may stop accepting frames without failing the producer.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SinkIoFailureIsSuppressedOnlyWhenEarlyCloseIsAllowed(bool allowEarlyPipeClose)
    {
        using var input = new Vid1PosterTestStream(Vid1DecodedMediaTestFixture.IntraVideo(3));
        var source = Vid1VideoStream.Open(input, null, cancellationToken: TestContext.Current.CancellationToken);
        var failure = new IOException("Synthetic encoder pipe failure.");
        using var sink = new ObservedSink(failure: failure);
        if (allowEarlyPipeClose)
        {
            await Vid1VideoConverter.PipeNativeFramesAsync(sink, source, frameLimit: 3, allowEarlyPipeClose: true,
                progress: null, cancellationToken: TestContext.Current.CancellationToken);
        }
        else
        {
            var error = await Assert.ThrowsAsync<IOException>(() =>
                Vid1VideoConverter.PipeNativeFramesAsync(sink, source, frameLimit: 3, allowEarlyPipeClose: false,
                    progress: null, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Same(failure, error);
        }

        Assert.Equal(1, sink.WriteAttempts);
        Assert.Equal(0, sink.Length);
        Assert.Equal(TestContext.Current.CancellationToken, sink.LastWriteToken);
        Assert.False(input.WasDisposed);
        Assert.True(sink.CanWrite);
    }

    /// <summary>The original indexed source remains readable throughout the pipeline and closes on every converter exit.</summary>
    /// <param name="completion">Whether the injected pipeline succeeds, cancels, returns failure or throws.</param>
    [Theory]
    [InlineData("success")]
    [InlineData("cancel")]
    [InlineData("failure")]
    [InlineData("throw")]
    public void ConverterRetainsInputUntilPipelineReturnsAndThenDisposesIt(string completion)
    {
        using var directory = new VideoConversionTestDirectory();
        var inputPath = Path.Combine(directory.Path, "movie.vid");
        var outputPath = Path.Combine(directory.Path, "movie.mp4");
        var data = Vid1DecodedMediaTestFixture.IntraVideo(3);
        File.WriteAllBytes(inputPath, data);
        File.WriteAllBytes(outputPath, StaleOutput);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var token = completion == "cancel" ? cancellation.Token : TestContext.Current.CancellationToken;
        Vid1VideoStream? retainedSource = null;
        string? retainedStagePath = null;
        const string pipelineFailure = "Synthetic indexed conversion failure.";
        Vid1VideoConverter.NativeDecodePipelineRunner pipeline =
            (ffmpegPath, source, _, audioPaths, stagePath, _, actualToken, out error) =>
            {
                retainedSource = source;
                retainedStagePath = stagePath;
                Assert.Equal("synthetic-ffmpeg", ffmpegPath);
                Assert.Equal(token, actualToken);
                Assert.Empty(audioPaths);
                Assert.Equal(3, source.Header.FrameCount);
                Assert.Equal(1, source.ReadFrame(1, cancellationToken: actualToken).Index);
                File.WriteAllBytes(stagePath, ReplacementOutput);
                Assert.Equal(0, source.ReadFrame(0, cancellationToken: actualToken).Index);
                error = "";
                switch (completion)
                {
                    case "cancel":
                        cancellation.Cancel();
                        return true;
                    case "failure":
                        error = pipelineFailure;
                        return false;
                    case "throw":
                        throw new IOException(pipelineFailure);
                    default:
                        return true;
                }
            };

        var result = Vid1VideoConverter.ConvertToMp4(inputPath, directory.Path, () => "synthetic-ffmpeg", pipeline,
            cancellationToken: token);

        Assert.NotNull(retainedSource);
        Assert.NotNull(retainedStagePath);
        Assert.Throws<ObjectDisposedException>(() => retainedSource.ReadFrame(0,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(File.Exists(retainedStagePath));
        Assert.Equal(data, File.ReadAllBytes(inputPath));
        if (completion == "success")
        {
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(outputPath, result.OutputPath);
            Assert.Equal(ReplacementOutput, File.ReadAllBytes(outputPath));
        }
        else
        {
            Assert.False(result.Success);
            Assert.Equal(completion == "cancel" ? "Cancelled" : pipelineFailure, result.ErrorMessage);
            Assert.Equal(StaleOutput, File.ReadAllBytes(outputPath));
        }
    }

    /// <summary>Conversion uses the first VIDH and preserves eager admission when later optional HEAD metadata is malformed.</summary>
    [Fact]
    public void ConversionKeepsFirstVideoHeaderAndIgnoresMalformedLaterOptionalHeader()
    {
        var malformedAudio = Vid1VideoTestBuilder.BuildChunk("AUDH", new byte[8]);
        BinaryPrimitives.WriteUInt32BigEndian(malformedAudio.AsSpan(4), uint.MaxValue);
        var data = WithHeadChildren(
            Vid1VideoTestBuilder.CreateVidhChunk(16, 16, 1, 30, 1),
            Vid1VideoTestBuilder.CreateVidhChunk(32, 32, 99, 24, 1), malformedAudio);
        Assert.True(Vid1VideoFile.TryParse(data, "movie.vid", out var eager, out var error), error);
        Assert.NotNull(eager);
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 3 };

        var source = Vid1VideoStream.OpenForVideoConversion(input, "movie.vid",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(16, source.Header.Width);
        Assert.Equal(16, source.Header.Height);
        Assert.Equal(1, source.Header.FrameCount);
        Assert.Equal(30, source.Header.FrameRateNumerator);
        Assert.Equal(1, source.Header.FrameRateDenominator);
        Assert.Equal(Assert.Single(eager.Frames).Bitstream,
            source.ReadFrame(0, cancellationToken: TestContext.Current.CancellationToken).Bitstream);
        Assert.Throws<InvalidDataException>(() => Vid1VideoStream.Open(input, "movie.vid",
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(input.WasDisposed);

        using var directory = new VideoConversionTestDirectory();
        var inputPath = Path.Combine(directory.Path, "movie.vid");
        File.WriteAllBytes(inputPath, data);
        var pipelineCalled = false;
        Vid1VideoConverter.NativeDecodePipelineRunner pipeline =
            (_, indexed, _, audioPaths, stagePath, _, token, out pipelineError) =>
            {
                pipelineCalled = true;
                Assert.Empty(audioPaths);
                Assert.Equal(16, indexed.Header.Width);
                Assert.Equal(1, indexed.Header.FrameCount);
                Assert.Equal(eager.Frames[0].Bitstream, indexed.ReadFrame(0, cancellationToken: token).Bitstream);
                File.WriteAllBytes(stagePath, ReplacementOutput);
                pipelineError = "";
                return true;
            };

        var result = Vid1VideoConverter.ConvertToMp4(inputPath, directory.Path, () => "synthetic-ffmpeg", pipeline,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(pipelineCalled);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(ReplacementOutput, File.ReadAllBytes(Path.Combine(directory.Path, "movie.mp4")));
    }

    /// <summary>Ignoring optional metadata after VIDH never admits damage before VIDH or an invalid first video header.</summary>
    /// <param name="malformedBeforeVideo">Whether the damaged child precedes VIDH rather than being VIDH itself.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConversionStillRejectsMalformedRequiredHeader(bool malformedBeforeVideo)
    {
        var validVideo = Vid1VideoTestBuilder.CreateVidhChunk(16, 16, 1, 30, 1);
        var invalidChild = malformedBeforeVideo
            ? Vid1VideoTestBuilder.BuildChunk("JUNK", new byte[8])
            : Vid1VideoTestBuilder.CreateVidhChunk(0, 16, 1, 30, 1);
        if (malformedBeforeVideo)
        {
            BinaryPrimitives.WriteUInt32BigEndian(invalidChild.AsSpan(4), uint.MaxValue);
        }

        var data = WithHeadChildren(invalidChild, validVideo);
        Assert.False(Vid1VideoFile.TryParse(data, "movie.vid", out _, out _));
        using var input = new Vid1PosterTestStream(data) { MaximumRead = 3 };

        Assert.Throws<InvalidDataException>(() => Vid1VideoStream.OpenForVideoConversion(input, "movie.vid",
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(input.WasDisposed);
    }

    /// <summary>Combines independently authored HEAD children with one complete synthetic frame.</summary>
    private static byte[] WithHeadChildren(params byte[][] children)
    {
        using var head = new MemoryStream();
        head.Write(new byte[4]);
        foreach (var child in children)
        {
            head.Write(child);
        }

        using var container = new MemoryStream();
        container.Write(Vid1VideoTestBuilder.BuildChunk("VID1", new byte[0x18]));
        container.Write(Vid1VideoTestBuilder.BuildChunk("HEAD", head.ToArray()));
        container.Write(Vid1VideoTestBuilder.CreateFrameChunk(new Vid1SyntheticVideoFrameSpec(0x20FF,
            IntraDcThresholdIndex: 7, Quantizer: 31, CodedPayload: [0x8C, 0, 0, 0])));
        return container.ToArray();
    }

    /// <summary>Records real completed sink writes and can inject cancellation or the encoder's original I/O failure.</summary>
    private sealed class ObservedSink(Action? afterWrite = null, IOException? failure = null) : MemoryStream
    {
        /// <summary>The number of writes offered to the encoder sink.</summary>
        internal int WriteAttempts { get; private set; }

        /// <summary>The exact token accompanying the most recent write.</summary>
        internal CancellationToken LastWriteToken { get; private set; }

        /// <summary>Writes an entire frame before invoking the completion hook, or returns the configured sink failure.</summary>
        /// <param name="buffer">One caller-owned RGB frame.</param>
        /// <param name="cancellationToken">The original conversion job token.</param>
        /// <returns>A completed write or the exact configured exception.</returns>
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteAttempts++;
            LastWriteToken = cancellationToken;
            if (failure is not null)
            {
                return ValueTask.FromException(failure);
            }

            base.Write(buffer.Span);
            afterWrite?.Invoke();
            return ValueTask.CompletedTask;
        }

        /// <summary>Routes the array overload through the same observed frame write without duplicating completion.</summary>
        /// <param name="buffer">The source array.</param><param name="offset">The first source byte.</param>
        /// <param name="count">The complete write length.</param><param name="cancellationToken">The conversion token.</param>
        /// <returns>The single observed write task.</returns>
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }
    }
}
