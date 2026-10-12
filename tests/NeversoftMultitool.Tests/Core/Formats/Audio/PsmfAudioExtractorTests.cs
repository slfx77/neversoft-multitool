using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class PsmfAudioExtractorTests(TestPaths paths)
{
    private const string RemixBuild = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string Project8FinalBuild = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";
    private const string Project8Rev1Build = "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)";
    private static readonly int[] AtracFrameSizes = [568, 752];
    /// <summary>The synthetic video's body starts after the fixed pack and PES headers.</summary>
    private static readonly int[] _videoPayloadOffsets = [0x800 + 14 + 6];
    /// <summary>PCM boundary and signed samples used to verify exact published WAV bytes.</summary>
    private static readonly short[] _sourcePcm = [short.MinValue, short.MaxValue, 123, -456];

    /// <summary>Source metadata matches original byte probing while preserving truthful silent and malformed results.</summary>
    /// <param name="forwardOnly">Whether a bounded Shared snapshot is necessary.</param>
    /// <param name="kind">Zero selects audio, one selects video-only and two selects malformed input.</param>
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void SourceMetadataMatchesBytesWithoutReadingVideoPayload(bool forwardOnly, int kind)
    {
        var token = TestContext.Current.CancellationToken;
        var data = kind switch
        {
            0 => PsmfTestBuilder.Create(3, 568, splitPayload: true),
            1 => PsmfTestBuilder.CreateVideoOnly(),
            _ => "invalid"u8.ToArray()
        };
        var original = data.ToArray();
        var expected = PsmfAudioExtractor.Probe(data, token);
        using var seekable = new Vid1AudioStreamingInput(data, _videoPayloadOffsets) { RejectPayloads = true };
        using var sequential = new EncodedVideoTestCursor(data);
        using var source = new WavePassThroughTestSource("metadata.PMF", () => forwardOnly ? sequential : seekable);

        var actual = PsmfAudioExtractor.ProbeSource(source, token);

        Assert.Equal(expected, actual);
        Assert.Equal(original, data);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        if (kind == 2)
        {
            Assert.Null(actual);
        }
        else
        {
            Assert.NotNull(actual);
            Assert.Equal(kind == 0, actual.HasAudio);
        }
        if (forwardOnly)
        {
            Assert.Equal(data.Length, sequential.BytesRead);
            Assert.InRange(sequential.MaximumRequestedBytes, 1, 64 * 1024);
            Assert.Equal(0, sequential.MetadataReads);
            Assert.False(sequential.CanRead);
        }
        else
        {
            Assert.Empty(seekable.TouchedPayloads);
            Assert.True(seekable.IsDisposed);
        }
    }

    /// <summary>Pre-canceled metadata never opens a PMF source or substitutes a different cancellation token.</summary>
    /// <returns>Completion after original-token and zero-access assertions.</returns>
    [Fact]
    public async Task SourceMetadataPreCancellationHasNoAccess()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var source = new WavePassThroughTestSource("cancel.pmf",
            () => throw new IOException("Canceled metadata must not open."));

        var actual = Assert.Throws<OperationCanceledException>(() =>
            PsmfAudioExtractor.ProbeSource(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Metadata source I/O remains primary when the same cursor also fails its first close attempt.</summary>
    /// <returns>Completion after an explicit retry of the exact failed cursor.</returns>
    [Fact]
    public async Task SourceMetadataReadFailureRetainsIndependentCursorCleanup()
    {
        var readFailure = new IOException("Original PMF metadata read failed.");
        var closeFailure = new IOException("Independent PMF cursor close failed.");
        using var cursor = new AudioRetirementTestStream(PsmfTestBuilder.CreateVideoOnly())
        {
            ReadFailure = readFailure,
            CloseFailure = closeFailure,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("failed.pmf", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            PsmfAudioExtractor.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Same(readFailure, actual);
        Assert.Same(closeFailure, actual.Data["AudioSourceInput.InputCleanupFailure"]);
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync().AsTask();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Completed PMF metadata retains a failed cursor before its outer source lease through retry and pending close.</summary>
    /// <returns>Completion after controlled cursor drainage and ordered source-lease retirement.</returns>
    [Fact]
    public async Task SourceMetadataCursorRetiresBeforeBorrowedLease()
    {
        var token = TestContext.Current.CancellationToken;
        var order = new List<string>();
        var cleanup = new IOException("PMF metadata cursor is still busy.");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cursor = new AudioRetirementTestStream(PsmfTestBuilder.Create(2, 568))
        {
            CloseFailure = cleanup,
            CloseFailuresRemaining = 2
        };
        cursor.BeforeClose = () =>
        {
            order.Add("cursor");
            if (cursor.DisposeAttempts == 3)
            {
                started.TrySetResult();
                completion.Task.GetAwaiter().GetResult();
            }
        };
        using var source = new WavePassThroughTestSource("retained.pmf", () => cursor);
        var lease = new AssetInputRetirementFixture("lease", order);

        var actual = Assert.Throws<IOException>(() => PsmfAudioExtractor.ProbeSource(source, token));

        Assert.Same(cleanup, actual);
        var metadata = Assert.IsType<PsmfAudioProbeResult>(actual.Data["AudioSourceInput.OperationResult"]);
        Assert.True(metadata.HasAudio);
        Assert.Equal(2 * 2048 / 44_100.0, metadata.DurationSeconds);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Task? pending = null;
        try
        {
            Assert.Same(cleanup, await Assert.ThrowsAsync<IOException>(() => RetireAttemptAsync(owner)));
            Assert.False(cursor.Closed);
            Assert.Equal(0, lease.Attempts);
            pending = Task.Run(async () => await RetireAttemptAsync(owner), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(pending.IsCompleted);
            Assert.False(cursor.Closed);
            Assert.Equal(0, lease.Attempts);
        }
        finally
        {
            completion.TrySetResult();
            await (pending ?? RetireAttemptAsync(owner)).WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        Assert.True(cursor.Closed);
        Assert.Equal(3, cursor.DisposeAttempts);
        Assert.Equal(1, lease.Attempts);
        Assert.Equal("lease", order[^1]);
        Assert.Equal(4, order.Count);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Source-backed PMF preserves exact ATRAC frame bodies and PCM bytes without reading the whole movie.</summary>
    /// <param name="forwardOnly">Whether Shared must first capture a bounded, unknown-length source snapshot.</param>
    /// <returns>Completion after exact publication and source-retirement assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceConversionPreservesExactOmaAndWave(bool forwardOnly)
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var data = PsmfTestBuilder.Create(2, 752, splitPayload: true);
        var original = data.ToArray();
        using var seekable = new Vid1AudioStreamingInput(data, _videoPayloadOffsets) { RejectPayloads = true };
        using var sequential = new EncodedVideoTestCursor(data);
        using var source = new WavePassThroughTestSource("original.PMF", () => forwardOnly ? sequential : seekable);
        var expectedWave = Path.Combine(directory.Path, "expected.wav");
        WavWriter.WritePcm16(expectedWave, 44_100, 2, _sourcePcm);
        var expectedWaveBytes = await File.ReadAllBytesAsync(expectedWave, token);
        string? omaPath = null;
        AudioPcmTranscoder transcoder = (input, output, out error, receivedToken) =>
        {
            Assert.Equal(token, receivedToken);
            omaPath = input;
            var oma = File.ReadAllBytes(input);
            Assert.Equal(96 + 2 * (752 - 8), oma.Length);
            Assert.True(oma.AsSpan(0, 4).SequenceEqual("EA3\0"u8));
            Assert.Equal(0x285C, BinaryPrimitives.ReadUInt16BigEndian(oma.AsSpan(34)));
            Assert.Equal(PsmfTestBuilder.GetFrameBodies(data), oma.AsSpan(96).ToArray());
            WavWriter.WritePcm16(output, 44_100, 2, _sourcePcm);
            error = "";
            return true;
        };

        var result = PsmfAudioExtractor.ConvertSourceToWav(source, "renamed", directory.Path, transcoder, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(expectedWaveBytes, await File.ReadAllBytesAsync(Path.Combine(directory.Path, "renamed.wav"), token));
        Assert.Equal(original, data);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.NotNull(omaPath);
        Assert.False(File.Exists(omaPath));
        if (forwardOnly)
        {
            Assert.Equal(data.Length, sequential.BytesRead);
            Assert.InRange(sequential.MaximumRequestedBytes, 1, 64 * 1024);
            Assert.Equal(0, sequential.MetadataReads);
            Assert.False(sequential.CanRead);
        }
        else
        {
            Assert.Empty(seekable.TouchedPayloads);
            Assert.InRange(seekable.MaximumRequested, 1, ushort.MaxValue);
            Assert.True(seekable.IsDisposed);
        }
    }

    /// <summary>Video-only source input keeps its skipped result without codec discovery or private output.</summary>
    [Fact]
    public void SourceVideoOnlySkipsWithoutCallingDecoder()
    {
        using var directory = new AudioConversionTestDirectory();
        var data = PsmfTestBuilder.CreateVideoOnly();
        using var cursor = new Vid1AudioStreamingInput(data, _videoPayloadOffsets) { RejectPayloads = true };
        using var source = new WavePassThroughTestSource("silent.pmf", () => cursor);
        AudioPcmTranscoder transcoder = (_, _, out error, _) =>
        {
            error = "Unexpected decoder admission.";
            Assert.Fail(error);
            return false;
        };

        var result = PsmfAudioExtractor.ConvertSourceToWav(source, "silent", directory.Path, transcoder,
            TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.Equal("PSMF contains no ATRAC3+ audio stream", result.ErrorMessage);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
        Assert.Empty(cursor.TouchedPayloads);
        Assert.True(cursor.IsDisposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A normalized demux failure still exposes the exact original input I/O error through the source observer.</summary>
    [Fact]
    public void SourceReadFailurePreservesOriginalException()
    {
        using var directory = new AudioConversionTestDirectory();
        var failure = new IOException("Original archive member read failed.");
        using var cursor = new AudioRetirementTestStream(PsmfTestBuilder.CreateVideoOnly()) { ReadFailure = failure };
        using var source = new WavePassThroughTestSource("failed.pmf", () => cursor);

        var actual = Assert.Throws<IOException>(() => PsmfAudioExtractor.ConvertSourceToWav(source, "failed",
            directory.Path, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.True(cursor.Closed);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during bounded forward preparation closes its cursor before codec or output admission.</summary>
    [Fact]
    public void CancellationDuringSourceSnapshotPreservesCallerToken()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new EncodedVideoTestCursor(PsmfTestBuilder.Create(2, 568))
        {
            AfterFirstRead = cancellation.Cancel
        };
        using var source = new WavePassThroughTestSource("cancel.pmf", () => cursor);

        var actual = Assert.Throws<OperationCanceledException>(() => PsmfAudioExtractor.ConvertSourceToWav(source,
            "cancel", directory.Path, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.False(cursor.CanRead);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>Failed and pending decoder retirement keeps the OMA, source cursor or snapshot and outer lease in order.</summary>
    /// <param name="forwardOnly">Whether the source operation retains a real Shared snapshot.</param>
    /// <param name="canceled">Whether the marked primary is original-token cancellation instead of I/O failure.</param>
    /// <returns>Completion after a failed retry, a controlled pending retry and eventual ordered retirement.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MarkedDecoderFailureRetainsOmaAndSourceUntilDrain(bool forwardOnly, bool canceled)
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var order = new List<string>();
        var process = new AssetInputRetirementFixture("process", order, failures: 1);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drain = new AssetInputAsyncRetirementFixture("drain", order, completion.Task);
        var lease = new AssetInputRetirementFixture("lease", order);
        var data = PsmfTestBuilder.Create(2, 568, splitPayload: true);
        using var seekable = new AudioRetirementTestStream(data) { BeforeClose = () => order.Add("input") };
        using var sequential = new EncodedVideoTestCursor(data);
        using var source = new WavePassThroughTestSource("retained.pmf", () => forwardOnly ? sequential : seekable);
        var finalPath = Path.Combine(directory.Path, "retained.wav");
        var previous = new byte[] { 7, 8, 9 };
        await File.WriteAllBytesAsync(finalPath, previous, token);
        Exception primary = canceled ? new OperationCanceledException(cancellation.Token) : new IOException("Pending decoder.");
        primary.Data[StreamingMediaProcess.RetirementDataKey] =
            new MediaInputOwner(new ExploreArchiveOwner(process), drain);
        string? omaPath = null;
        AudioPcmTranscoder transcoder = (input, _, out error, receivedToken) =>
        {
            Assert.Equal(cancellation.Token, receivedToken);
            omaPath = input;
            Assert.True(File.Exists(input));
            error = "";
            if (canceled)
            {
                cancellation.Cancel();
            }
            throw primary;
        };

        var actual = Assert.ThrowsAny<Exception>(() => PsmfAudioExtractor.ConvertSourceToWav(source, "retained",
            directory.Path, transcoder, cancellation.Token));

        Assert.Same(primary, actual);
        Assert.NotNull(omaPath);
        Assert.Equal(omaPath, actual.Data[PsmfAudioExtractor.PreparedInputPathDataKey]);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Task? pending = null;
        try
        {
            Assert.True(File.Exists(omaPath));
            Assert.True(forwardOnly ? sequential.CanRead : seekable.CanRead);
            IOException? retirementFailure = null;
            try
            {
                await RetireAttemptAsync(owner);
            }
            catch (IOException error)
            {
                retirementFailure = error;
            }
            Assert.Same(process.Failure, retirementFailure);
            Assert.True(File.Exists(omaPath));
            Assert.Equal(0, lease.Attempts);
            pending = RetireAttemptAsync(owner);
            await drain.Started.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(pending.IsCompleted);
            Assert.True(File.Exists(omaPath));
            Assert.True(forwardOnly ? sequential.CanRead : seekable.CanRead);
            Assert.Equal(previous, await File.ReadAllBytesAsync(finalPath, token));
            Assert.Equal(0, lease.Attempts);
        }
        finally
        {
            completion.TrySetResult();
            await (pending ?? RetireAttemptAsync(owner)).WaitAsync(TimeSpan.FromSeconds(5), token);
        }

        Assert.False(File.Exists(omaPath));
        Assert.False(forwardOnly ? sequential.CanRead : seekable.CanRead);
        Assert.Equal(1, lease.Attempts);
        Assert.Equal(2, process.Attempts);
        Assert.Equal("process", order[0]);
        Assert.Equal("process", order[1]);
        Assert.Equal("drain", order[2]);
        Assert.Equal("lease", order[^1]);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        if (canceled)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
        }
    }

    /// <summary>Converts one fresh, Task-backed owner retirement attempt into a reusable task.</summary>
    /// <param name="owner">The existing retryable owner whose failed attempt must finish before its next invocation.</param>
    /// <returns>The same attempt's task; conversion consumes its new ValueTask wrapper exactly once.</returns>
    /// <remarks>MediaInputOwner returns a fresh wrapper around its retained Task, including a new Task after failure.
    /// Repeated attempts exercise that explicit retry contract without reusing a ValueTask in this test.</remarks>
    private static Task RetireAttemptAsync(MediaInputOwner owner) => owner.DisposeAsync().AsTask();

    [Theory]
    [InlineData("return-true", false)]
    [InlineData("return-false", false)]
    [InlineData("throw", false)]
    [InlineData("return-true", true)]
    [InlineData("return-false", true)]
    [InlineData("throw", true)]
    public void CancellationDuringTranscode_EscapesAndCleansTheDemuxedOma(string outcome, bool pathBacked)
    {
        using var temp = new CompressedAudioCancellationDirectory();
        var source = PsmfTestBuilder.Create(3, 568, true);
        var sourcePath = Path.Combine(temp.Path, "movie.pmf");
        if (pathBacked)
        {
            File.WriteAllBytes(sourcePath, source);
        }

        CompressedAudioCancellationTests.AssertTranscoderCancellation(temp.Path, outcome,
            (transcoder, token) => pathBacked
                ? PsmfAudioExtractor.ConvertToWav(sourcePath, "converted", temp.Path, transcoder, token)
                : PsmfAudioExtractor.ConvertToWav(source, "converted", temp.Path, transcoder, token));
        if (pathBacked)
        {
            Assert.Equal(source, File.ReadAllBytes(sourcePath));
        }
    }

    [Fact]
    public void Probe_ConcatenatesPesPayloadsAndConsumesWholeAtracFrames()
    {
        var data = PsmfTestBuilder.Create(3, 568, true);

        var probe = PsmfAudioExtractor.Probe(data, TestContext.Current.CancellationToken);

        Assert.NotNull(probe);
        Assert.True(probe.HasAudio);
        Assert.Equal(0, probe.PrivateStreamId);
        Assert.Equal(2, probe.PacketCount);
        Assert.Equal(3, probe.FrameCount);
        Assert.Equal(568, probe.FrameSize);
        Assert.Equal(44_100, probe.SampleRate);
        Assert.Equal(2, probe.Channels);
        Assert.Equal(3 * 2048 / 44_100.0, probe.DurationSeconds);
    }

    [Fact]
    public void Probe_MapsAtracLayoutIdToItsChannelCount()
    {
        var data = PsmfTestBuilder.Create(
            1,
            568,
            channelLayoutId: 5);

        var probe = PsmfAudioExtractor.Probe(data, TestContext.Current.CancellationToken);

        Assert.NotNull(probe);
        Assert.Equal(6, probe.Channels);
    }

    [Fact]
    public void TryWriteOma_StripsEightBytePsmfFrameHeaders()
    {
        var data = PsmfTestBuilder.Create(2, 752, true);
        var outputPath = Path.Combine(
            Path.GetTempPath(),
            $"nmt-psmf-audio-{Guid.NewGuid():N}.oma");

        try
        {
            var success = PsmfAudioExtractor.TryWriteOma(data, outputPath, out var probe, out var error, TestContext.Current.CancellationToken);

            Assert.True(success, error);
            Assert.True(probe.HasAudio);
            var oma = File.ReadAllBytes(outputPath);
            Assert.Equal(96 + 2 * (752 - 8), oma.Length);
            Assert.True(oma.AsSpan(0, 4).SequenceEqual("EA3\0"u8));
            Assert.Equal(96, oma[5]);
            Assert.Equal(0xFF, oma[6]);
            Assert.Equal(0xFF, oma[7]);
            Assert.Equal(1, oma[32]);
            Assert.Equal(0x285C, BinaryPrimitives.ReadUInt16BigEndian(oma.AsSpan(34)));

            var expectedBodies = PsmfTestBuilder.GetFrameBodies(data);
            Assert.Equal(expectedBodies, oma.AsSpan(96).ToArray());
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    [Fact]
    public void Probe_VideoOnlyPsmfReportsNoAudioWithoutInventingOma()
    {
        var data = PsmfTestBuilder.CreateVideoOnly();
        var outputPath = Path.Combine(
            Path.GetTempPath(),
            $"nmt-psmf-silent-{Guid.NewGuid():N}.oma");

        try
        {
            var probe = PsmfAudioExtractor.Probe(data, TestContext.Current.CancellationToken);
            var success = PsmfAudioExtractor.TryWriteOma(data, outputPath, out var writtenProbe, out var error, TestContext.Current.CancellationToken);

            Assert.NotNull(probe);
            Assert.False(probe.HasAudio);
            Assert.True(success, error);
            Assert.False(writtenProbe.HasAudio);
            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    [Fact]
    public void Probe_AllowsDeclaredMpegPsStuffingAndPaddingButRejectsUnframedGarbage()
    {
        var framed = PsmfTestBuilder.CreateVideoOnlyWithStuffingAndPadding();
        var garbage = PsmfTestBuilder.CreateVideoOnlyWithTrailingGarbage();

        var framedProbe = PsmfAudioExtractor.Probe(framed, TestContext.Current.CancellationToken);

        Assert.NotNull(framedProbe);
        Assert.False(framedProbe.HasAudio);
        Assert.Null(PsmfAudioExtractor.Probe(garbage, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertToWav_PathAndArchiveBytesPublishValidatedPcm(bool archiveBytes)
    {
        using var temp = new TempDirectory();
        var data = PsmfTestBuilder.Create(2, 568, true);
        var inputPath = Path.Combine(temp.Path, "movie.pmf");
        File.WriteAllBytes(inputPath, data);
        string? stagedOma = null;

        AudioPcmTranscoder transcoder =
            (omaPath, wavPath, out error, _) =>
            {
                stagedOma = omaPath;
                Assert.True(File.Exists(omaPath));
                Assert.True(File.ReadAllBytes(omaPath).AsSpan(0, 4).SequenceEqual("EA3\0"u8));
                WavWriter.WritePcm16(wavPath, 44_100, 2, [0, 0, 0, 0]);
                error = "";
                return true;
            };

        var result = archiveBytes
            ? PsmfAudioExtractor.ConvertToWav(data, "soundtrack", temp.Path, transcoder, TestContext.Current.CancellationToken) : PsmfAudioExtractor.ConvertToWav(inputPath, "soundtrack", temp.Path, transcoder, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(
            Path.Combine(temp.Path, "soundtrack.wav"),
            44_100,
            2, cancellationToken: TestContext.Current.CancellationToken));
        Assert.NotNull(stagedOma);
        Assert.False(File.Exists(stagedOma));
    }

    [Fact]
    public void ConvertToWav_VideoOnlyPsmfSkipsWithoutCallingFfmpeg()
    {
        using var temp = new TempDirectory();
        var transcoderCalled = false;
        AudioPcmTranscoder transcoder =
            (_, _, out error, _) =>
            {
                transcoderCalled = true;
                error = "unexpected";
                return false;
            };

        var result = PsmfAudioExtractor.ConvertToWav(PsmfTestBuilder.CreateVideoOnly(), "silent", temp.Path, transcoder, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.True(result.Skipped);
        Assert.Contains("no ATRAC3+ audio", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(transcoderCalled);
        Assert.False(File.Exists(Path.Combine(temp.Path, "silent.wav")));
    }

    [Fact]
    public void Probe_PartialFinalAtracFrameFailsClosed()
    {
        var data = PsmfTestBuilder.Create(2, 568, truncateAudioBytes: 1);
        var outputPath = Path.Combine(
            Path.GetTempPath(),
            $"nmt-psmf-partial-{Guid.NewGuid():N}.oma");

        try
        {
            Assert.Null(PsmfAudioExtractor.Probe(data, cancellationToken: TestContext.Current.CancellationToken));
            Assert.False(PsmfAudioExtractor.TryWriteOma(data, outputPath, out _, out var error, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("partial frame", error, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    [Fact]
    public void ProbeVideo_ValidPsmfWithStrictAtracStreamIsSupported()
    {
        var path = FormatProbeTestHelper.CreateTempFile(
            ".pmf",
            PsmfTestBuilder.Create(1, 568));

        try
        {
            var result = FormatProbe.ProbeVideo(path);

            Assert.Equal(FormatProbe.FormatSupport.Supported, result.Support);
            Assert.Equal("PSMF Video (PSP)", result.FormatName);
            Assert.Null(result.UnsupportedReason);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ProbeAudio_DistinguishesAtracSoundtrackFromVideoOnlyPsmf()
    {
        var audioPath = FormatProbeTestHelper.CreateTempFile(
            ".pmf",
            PsmfTestBuilder.Create(3, 568));
        var silentPath = FormatProbeTestHelper.CreateTempFile(
            ".pmf",
            PsmfTestBuilder.CreateVideoOnly());

        try
        {
            var audio = FormatProbe.ProbeAudio(audioPath);
            var silent = FormatProbe.ProbeAudio(silentPath);

            Assert.Equal(FormatProbe.FormatSupport.Supported, audio.Support);
            Assert.Equal("PSMF ATRAC3+ Audio", audio.FormatName);
            Assert.Contains("44100 Hz", audio.UnsupportedReason, StringComparison.Ordinal);
            Assert.Equal(FormatProbe.FormatSupport.Unsupported, silent.Support);
            Assert.Contains("no ATRAC3+ audio", silent.UnsupportedReason, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(audioPath);
            File.Delete(silentPath);
        }
    }

    [Fact]
    public void AudioTabMetadata_PathAndArchivePredicatesExposeOnlyAuthoredAudio()
    {
        using var temp = new TempDirectory();
        var audio = PsmfTestBuilder.Create(2, 568);
        var silent = PsmfTestBuilder.CreateVideoOnly();
        var audioPath = Path.Combine(temp.Path, "movie.PMF");
        var silentPath = Path.Combine(temp.Path, "icon.pmf");
        File.WriteAllBytes(audioPath, audio);
        File.WriteAllBytes(silentPath, silent);

        Assert.True(PsmfAudioExtractor.Probe(audioPath, TestContext.Current.CancellationToken)?.HasAudio);
        Assert.False(PsmfAudioExtractor.Probe(silentPath, TestContext.Current.CancellationToken)?.HasAudio);
        Assert.True(PsmfAudioExtractor.Probe(audio, TestContext.Current.CancellationToken)?.HasAudio);
        Assert.False(PsmfAudioExtractor.Probe(silent, TestContext.Current.CancellationToken)?.HasAudio);
        Assert.Equal(
            2 * 2048 / 44_100.0,
            AudioDurationProbe.Probe("PMF", audio));
    }

    [CorpusFact]
    public void Corpus_All334PmfFilesHaveExactlyConsumedAudioOrAreIntentionallySilent()
    {
        var files = new[] { RemixBuild, Project8FinalBuild, Project8Rev1Build }
            .SelectMany(build => paths.FindSampleFiles(build, "*.pmf"))
            .ToArray();
        Assert.Equal(334, files.Length);

        var probes = files.Select(path =>
        {
            var probe = PsmfAudioExtractor.Probe(path);
            Assert.NotNull(probe);
            return (Path: path, Probe: probe);
        }).ToArray();

        var audio = probes.Where(static item => item.Probe.HasAudio).ToArray();
        var silent = probes.Where(static item => !item.Probe.HasAudio).ToArray();
        Assert.Equal(333, audio.Length);
        Assert.Single(silent);
        Assert.Equal("ICON1.PMF", Path.GetFileName(silent[0].Path), true);
        Assert.All(audio, static item =>
        {
            Assert.Equal(0, item.Probe.PrivateStreamId);
            Assert.True(item.Probe.PacketCount > 0);
            Assert.True(item.Probe.FrameCount > 0);
            Assert.Equal(44_100, item.Probe.SampleRate);
            Assert.Equal(2, item.Probe.Channels);
            Assert.Contains(item.Probe.FrameSize, AtracFrameSizes);
        });
    }

    [CorpusFact]
    public void Corpus_EachAtracFrameLayoutProducesAacMp4AndPcmWav()
    {
        Assert.SkipWhen(SfdConverter.FindFfmpeg() == null, "ffmpeg is not installed");
        Assert.SkipWhen(SfdConverter.FindFfprobe() == null, "ffprobe is not installed");

        var representatives = new[] { RemixBuild, Project8FinalBuild, Project8Rev1Build }
            .SelectMany(build => paths.FindSampleFiles(build, "*.pmf"))
            .Select(path => (Path: path, Probe: PsmfAudioExtractor.Probe(path)))
            .Where(static item => item.Probe?.HasAudio == true)
            .GroupBy(static item => item.Probe!.FrameSize)
            .Select(static group => group.MinBy(item => new FileInfo(item.Path).Length))
            .OrderBy(static item => item.Probe!.FrameSize)
            .ToArray();
        Assert.Equal(AtracFrameSizes, representatives.Select(static item => item.Probe!.FrameSize));

        using var temp = new TempDirectory();
        foreach (var item in representatives)
        {
            var result = item.Probe!.FrameSize == 568
                ? SfdConverter.ConvertToMp4(
                    item.Path,
                    temp.Path,
                    previewQuality: true,
                    cancellationToken: TestContext.Current.CancellationToken)
                : SfdConverter.ConvertToMp4(
                    File.ReadAllBytes(item.Path),
                    $"layout_video_{item.Probe.FrameSize}",
                    temp.Path,
                    previewQuality: true,
                    cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, $"{item.Path}: {result.ErrorMessage}");

            var output = SfdConverter.Probe(result.OutputPath!);
            Assert.NotNull(output);
            Assert.Equal("h264", output.VideoCodec);
            Assert.Equal("aac", output.AudioCodec);
            Assert.Equal(44_100, output.AudioSampleRate);
            Assert.Equal(2, output.AudioChannels);

            var wavStem = $"layout_{item.Probe.FrameSize}";
            var wavResult = item.Probe.FrameSize == 568
                ? PsmfAudioExtractor.ConvertToWav(item.Path, wavStem, temp.Path)
                : PsmfAudioExtractor.ConvertToWav(
                    File.ReadAllBytes(item.Path),
                    wavStem,
                    temp.Path);
            Assert.True(wavResult.Success, $"{item.Path}: {wavResult.ErrorMessage}");
            Assert.True(XmaRiffAudio.IsPcm16WaveFile(
                Path.Combine(temp.Path, wavStem + ".wav"),
                44_100,
                2));
        }
    }

    [CorpusFact]
    public void Corpus_PreviouslyFailing1325FrameTrackNowConvertsWithCompleteAudio()
    {
        Assert.SkipWhen(SfdConverter.FindFfmpeg() == null, "ffmpeg is not installed");
        Assert.SkipWhen(SfdConverter.FindFfprobe() == null, "ffprobe is not installed");
        var input = paths.FindSampleFiles(Project8Rev1Build, "m_bts_bb.pmf").Single();
        var sourceAudio = PsmfAudioExtractor.Probe(input);
        Assert.NotNull(sourceAudio);
        Assert.Equal(1325, sourceAudio.FrameCount);
        Assert.Equal(752, sourceAudio.FrameSize);

        using var temp = new TempDirectory();
        var result = SfdConverter.ConvertToMp4(
            input,
            temp.Path,
            previewQuality: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var output = SfdConverter.Probe(result.OutputPath!);
        Assert.NotNull(output);
        Assert.Equal("aac", output.AudioCodec);
        Assert.Equal(2, output.AudioChannels);
        Assert.True(output.Duration.TotalSeconds > 60);

        var wavResult = PsmfAudioExtractor.ConvertToWav(
            input,
            "m_bts_bb_audio",
            temp.Path);
        Assert.True(wavResult.Success, wavResult.ErrorMessage);
        var wavData = File.ReadAllBytes(Path.Combine(temp.Path, "m_bts_bb_audio.wav"));
        Assert.True(RiffWaveReader.TryRead(wavData, out var wav));
        Assert.Equal(44_100, wav.SampleRate);
        Assert.Equal(2, wav.Channels);
        Assert.InRange(
            Math.Abs(wav.DataLength / (double)wav.AvgBytesPerSec - sourceAudio.DurationSeconds),
            0,
            1.0 / sourceAudio.SampleRate);
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly CompressedAudioCancellationDirectory _owned = new();

        public string Path => _owned.Path;

        public void Dispose()
        {
            _owned.Dispose();
        }
    }
}

internal static class PsmfTestBuilder
{
    private const int HeaderSize = 0x800;

    public static byte[] Create(
        int frameCount,
        int frameSize,
        bool splitPayload = false,
        int truncateAudioBytes = 0,
        int channelLayoutId = 2)
    {
        if (frameSize < 24 || (frameSize - 16) % 8 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameSize));
        }

        if (channelLayoutId is < 1 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(channelLayoutId));
        }

        var codecParameters = checked((ushort)(
            0x2000 | (channelLayoutId << 10) | ((frameSize - 16) / 8)));
        var elementary = new byte[checked(frameCount * frameSize - truncateAudioBytes)];
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var offset = frameIndex * frameSize;
            if (offset + 8 > elementary.Length)
            {
                break;
            }

            elementary[offset] = 0x0F;
            elementary[offset + 1] = 0xD0;
            BinaryPrimitives.WriteUInt16BigEndian(elementary.AsSpan(offset + 2), codecParameters);
            BinaryPrimitives.WriteUInt32BigEndian(elementary.AsSpan(offset + 4), (uint)frameIndex);
            for (var index = offset + 8; index < Math.Min(offset + frameSize, elementary.Length); index++)
            {
                elementary[index] = (byte)(index * 37 + frameIndex);
            }
        }

        using var programStream = new MemoryStream();
        WriteVideoPacket(programStream);
        if (splitPayload)
        {
            var split = Math.Min(173, elementary.Length);
            WritePrivatePacket(programStream, elementary.AsSpan(0, split));
            WritePrivatePacket(programStream, elementary.AsSpan(split));
        }
        else
        {
            WritePrivatePacket(programStream, elementary);
        }

        return Wrap(programStream.ToArray());
    }

    public static byte[] CreateVideoOnly()
    {
        using var programStream = new MemoryStream();
        WriteVideoPacket(programStream);
        return Wrap(programStream.ToArray());
    }

    public static byte[] CreateVideoOnlyWithStuffingAndPadding()
    {
        using var programStream = new MemoryStream();
        WriteVideoPacket(programStream, 3);
        programStream.Write([0x00, 0x00, 0x01, 0xBE, 0x00, 0x03, 0xFF, 0xFF, 0xFF]);
        return Wrap(programStream.ToArray());
    }

    public static byte[] CreateVideoOnlyWithTrailingGarbage()
    {
        using var programStream = new MemoryStream();
        WriteVideoPacket(programStream);
        programStream.WriteByte(0xFF);
        return Wrap(programStream.ToArray());
    }

    public static byte[] GetFrameBodies(byte[] psmf)
    {
        var probe = PsmfAudioExtractor.Probe(psmf)!;
        var frameSize = probe.FrameSize;
        var elementary = ExtractSyntheticElementaryStream(psmf);
        using var bodies = new MemoryStream();
        for (var offset = 0; offset < elementary.Length; offset += frameSize)
        {
            bodies.Write(elementary.AsSpan(offset + 8, frameSize - 8));
        }

        return bodies.ToArray();
    }

    private static byte[] Wrap(byte[] programStream)
    {
        var data = new byte[HeaderSize + programStream.Length];
        "PSMF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), HeaderSize);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), (uint)programStream.Length);
        programStream.CopyTo(data, HeaderSize);
        return data;
    }

    private static void WriteVideoPacket(Stream stream, int stuffingLength = 0)
    {
        WritePackHeader(stream, stuffingLength);
        stream.Write([0x00, 0x00, 0x01, 0xE0, 0x00, 0x04, 0x81, 0x00, 0x00, 0x00]);
    }

    private static void WritePrivatePacket(Stream stream, ReadOnlySpan<byte> payload)
    {
        WritePackHeader(stream);
        stream.Write([0x00, 0x00, 0x01, 0xBD]);
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)(12 + payload.Length)));
        stream.Write(length);
        stream.Write([0x81, 0x80, 0x05, 0x21, 0x00, 0x01, 0x00, 0x01]);
        stream.Write([0x00, 0x00, 0x00, 0x00]);
        stream.Write(payload);
    }

    private static void WritePackHeader(Stream stream, int stuffingLength = 0)
    {
        if (stuffingLength is < 0 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(stuffingLength));
        }

        stream.Write([0x00, 0x00, 0x01, 0xBA]);
        stream.Write([0x44, 0x00, 0x05, 0x3D, 0x1D, 0x11, 0x01, 0x86, 0xA3, (byte)(0xF8 | stuffingLength)]);
        for (var index = 0; index < stuffingLength; index++)
        {
            stream.WriteByte(0xFF);
        }
    }

    private static byte[] ExtractSyntheticElementaryStream(byte[] psmf)
    {
        using var elementary = new MemoryStream();
        var offset = HeaderSize;
        while (offset <= psmf.Length - 6)
        {
            if (psmf[offset] != 0x00
                || psmf[offset + 1] != 0x00
                || psmf[offset + 2] != 0x01
                || psmf[offset + 3] != 0xBD)
            {
                offset++;
                continue;
            }

            var packetLength = BinaryPrimitives.ReadUInt16BigEndian(psmf.AsSpan(offset + 4));
            var payloadOffset = offset + 6 + 12;
            elementary.Write(psmf.AsSpan(payloadOffset, packetLength - 12));
            offset += 6 + packetLength;
        }

        return elementary.ToArray();
    }
}
