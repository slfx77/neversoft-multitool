using System.Diagnostics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks conversion ownership after a child cannot drain, without launching an external decoder.</summary>
public sealed class AudioConversionRetirementTests
{
    /// <summary>The unchanged destination used to detect premature publication or deletion.</summary>
    private static readonly byte[] _previousOutput = [21, 43, 65, 87];

    /// <summary>The small encoded source retained by strict conversion tests.</summary>
    private static readonly byte[] _encoded = [1, 5, 9, 3, 7, 2];

    /// <summary>The decoded samples written to an actual transactional WAV stage before failure.</summary>
    private static readonly short[] _samples = [1234, -5678, 9012, -3456];

    /// <summary>Strict byte and streamed source conversion retain child-owned stages and inputs after failure or cancellation.</summary>
    /// <param name="streamed">Whether the real bounded source preparation route is used.</param>
    /// <param name="canceled">Whether the decoder throws cancellation with the original caller token.</param>
    /// <param name="failFirstRetirement">Whether the unfinished child rejects its first explicit retirement.</param>
    /// <returns>Completion after retryable retirement and unchanged source and destination checks.</returns>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task StrictConversionRetainsProcessThenStageThenInput(bool streamed, bool canceled,
        bool failFirstRetirement)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        using var source = new WavePassThroughTestSource("input.encoded", () => new MemoryStream(_encoded, false));
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, testToken);
        string? inputPath = null;
        string? stagePath = null;
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retirementFailure = new IOException("child remains active");
        var process = new AudioConversionRetirementTestOwner(
            () => AssertRetained(inputPath, stagePath, destination), drain.Task,
            failFirstRetirement ? retirementFailure : null);
        var expected = MarkedFailure(canceled, process, caller.Token);

        // Supplies an actual output stage but leaves the simulated process owning both files when it fails.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            Assert.Equal(caller.Token, token);
            inputPath = input;
            stagePath = output;
            Assert.Equal(_encoded, File.ReadAllBytes(input));
            WavWriter.WritePcm16(output, 8000, 1, _samples);
            error = string.Empty;
            CancelIfRequested(canceled, caller);
            throw expected;
        }

        Exception? actual;
        if (streamed)
        {
            actual = await Record.ExceptionAsync(() => StrictFfmpegAudioConverter.ConvertSourceAsync(source,
                "converted", directory.Path, "test", "unsupported", (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return (8000, 1);
                }, Decode, caller.Token));
        }
        else
        {
            actual = Record.Exception(() => StrictFfmpegAudioConverter.ConvertBytes(_encoded, ".encoded",
                "converted", directory.Path, 8000, 1, "test", Decode, caller.Token));
        }
        await AssertRetirementAsync(actual, expected, process, drain, retirementFailure,
            failFirstRetirement, inputPath, stagePath, destination,
            "StrictFfmpegAudioConverter.PreparedInputPath", testToken);
        Assert.False(source.Disposed);
        Assert.Equal(streamed ? 1 : 0, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Admitted mobile carriers retain their exact decoded range and transactional stage until the child drains.</summary>
    /// <param name="format">The existing mobile format, including recovered MP3 range handling.</param>
    /// <param name="failFirstRetirement">Whether a failed first retirement requires an explicit retry.</param>
    /// <returns>Completion after exact retained paths and unchanged borrowed bytes are verified.</returns>
    [Theory]
    [InlineData("AMR", false)]
    [InlineData("AMR", true)]
    [InlineData("MP3", false)]
    [InlineData("MP3", true)]
    public async Task MobileConversionRetainsProcessThenStageThenPreparedRange(string format,
        bool failFirstRetirement)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var encoded = format == "AMR" ? MobileAudioTestFixtures.Amr() : MobileAudioTestFixtures.RecoveredMp3();
        var original = encoded.ToArray();
        var admitted = format == "AMR" ? original : MobileAudioTestFixtures.RawMp3();
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, testToken);
        string? inputPath = null;
        string? stagePath = null;
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retirementFailure = new IOException("mobile child remains active");
        var process = new AudioConversionRetirementTestOwner(
            () => AssertRetained(inputPath, stagePath, destination), drain.Task,
            failFirstRetirement ? retirementFailure : null);
        var expected = MarkedFailure(false, process, testToken);

        // Preserves the existing probe and range staging while substituting only final decoding.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            Assert.Equal(testToken, token);
            inputPath = input;
            stagePath = output;
            Assert.Equal(admitted, File.ReadAllBytes(input));
            WavWriter.WritePcm16(output, format == "AMR" ? 8000 : 16000, format == "AMR" ? 1 : 2, _samples);
            error = string.Empty;
            throw expected;
        }

        var actual = Record.Exception(() => MobileAudioFormatSupport.ConvertToWav(format, encoded,
            "converted", directory.Path, Decode, testToken));
        await AssertRetirementAsync(actual, expected, process, drain, retirementFailure,
            failFirstRetirement, inputPath, stagePath, destination,
            "MobileAudioFormatSupport.PreparedInputPath", testToken);
        Assert.Equal(original, encoded);
    }

    /// <summary>Linked mobile cancellation preserves the original caller token and the failed child's retirement marker.</summary>
    /// <returns>Completion after both cancellations are observed and explicit retained-owner drainage succeeds.</returns>
    [Fact]
    public async Task MobileLinkedCancellationKeepsCallerTokenAndRetainedOwner()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, testToken);
        var encoded = MobileAudioTestFixtures.Amr();
        string? inputPath = null;
        string? stagePath = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failProcess = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new AudioConversionRetirementTestOwner(
            () => AssertRetained(inputPath, stagePath, destination), drain.Task);
        CancellationTokenSource? deadline = null;
        OperationCanceledException? processFailure = null;

        // Returns a marked linked-token failure instead of claiming that task completion proves child retirement.
        async Task<AudioProcessResult> Run(ProcessStartInfo _, CancellationToken processToken)
        {
            Assert.NotEqual(caller.Token, processToken);
            Assert.NotNull(inputPath);
            Assert.NotNull(stagePath);
            Assert.Equal(encoded, await File.ReadAllBytesAsync(inputPath, testToken));
            await File.WriteAllBytesAsync(stagePath, _previousOutput, testToken);
            entered.TrySetResult();
            await failProcess.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.True(processToken.IsCancellationRequested);
            processFailure = new OperationCanceledException("linked process cancellation", processToken);
            processFailure.Data[StreamingMediaProcess.RetirementDataKey] = process;
            throw processFailure;
        }

        // Uses the actual mobile runner's deadline/linking and conversion ownership, without an external process.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            inputPath = input;
            stagePath = output;
            return StrictFfmpegAudioConverter.RunMobileFfmpeg(input, output, "AMR", out error,
                findFfmpeg: _ => "controlled decoder", runProcess: Run,
                createDeadline: () => deadline = new CancellationTokenSource(), cancellationToken: token);
        }

        var conversion = Task.Run(() => MobileAudioFormatSupport.ConvertToWav("AMR", encoded,
            "converted", directory.Path, Decode, caller.Token), testToken);
        Exception? actual;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.NotNull(deadline);
            await deadline.CancelAsync();
            await caller.CancelAsync();
            Assert.False(conversion.IsCompleted);
            AssertRetained(inputPath, stagePath, destination);
        }
        finally
        {
            failProcess.TrySetResult();
            actual = await Record.ExceptionAsync(async () =>
            {
                await conversion.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            });
        }
        var canceled = Assert.IsAssignableFrom<OperationCanceledException>(actual);
        Assert.Equal(caller.Token, canceled.CancellationToken);
        Assert.NotNull(processFailure);
        Assert.Same(processFailure, canceled.InnerException);
        await AssertRetirementAsync(actual, canceled, process, drain, null, false,
            inputPath, stagePath, destination, "MobileAudioFormatSupport.PreparedInputPath", testToken);
    }

    /// <summary>A failed output-stage deletion retains the prepared input after the child already drained.</summary>
    /// <returns>Completion after releasing the stage handle and retrying only the unfinished prerequisites.</returns>
    [Fact]
    public async Task FailedStageDeletionKeepsPreparedInputAndDoesNotRetireProcessTwice()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows sharing modes provide the controlled stage-deletion failure.");
        var testToken = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, testToken);
        string? inputPath = null;
        string? stagePath = null;
        FileStream? retainedStage = null;
        var process = new AudioConversionRetirementTestOwner(
            () => AssertRetained(inputPath, stagePath, destination), Task.CompletedTask);
        var expected = MarkedFailure(false, process, testToken);

        // Denies stage deletion after actual WAV creation so child retirement alone cannot release its input.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            inputPath = input;
            stagePath = output;
            WavWriter.WritePcm16(output, 8000, 1, _samples);
            retainedStage = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read);
            error = string.Empty;
            throw expected;
        }

        IAsyncDisposable? retirement = null;
        try
        {
            var actual = Record.Exception(() => MobileAudioFormatSupport.ConvertToWav("AMR",
                MobileAudioTestFixtures.Amr(), "converted", directory.Path, Decode, testToken));
            retirement = actual?.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable;
            Assert.Same(expected, actual);
            Assert.NotNull(retirement);
            var failure = await Record.ExceptionAsync(() => retirement.DisposeAsync().AsTask());
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.Equal(1, process.Attempts);
            Assert.Equal(1, process.Completions);
            AssertRetained(inputPath, stagePath, destination);
        }
        finally
        {
            if (retainedStage is not null)
            {
                await retainedStage.DisposeAsync();
            }
            if (retirement is not null)
            {
                await retirement.DisposeAsync();
            }
        }
        Assert.False(File.Exists(stagePath));
        Assert.False(File.Exists(inputPath));
        Assert.Equal(1, process.Attempts);
        Assert.Equal(1, process.Completions);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, testToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Creates one exact decoder failure carrying ownership of an unfinished child.</summary>
    /// <param name="canceled">Whether to create cancellation rather than an ordinary I/O failure.</param>
    /// <param name="process">The owner that must drain before stage or input deletion.</param>
    /// <param name="token">The original caller token carried by cancellation.</param>
    /// <returns>The marked exception instance used by the decoder.</returns>
    private static Exception MarkedFailure(bool canceled, IAsyncDisposable process, CancellationToken token)
    {
        Exception failure = canceled ? new OperationCanceledException("decoder cancellation", token)
            : new IOException("decoder failed while child remains active");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = process;
        return failure;
    }

    /// <summary>Cancels from the synchronous decoder seam when the selected case requires cancellation.</summary>
    /// <param name="canceled">Whether cancellation is selected for this case.</param>
    /// <param name="caller">The original conversion cancellation source.</param>
    private static void CancelIfRequested(bool canceled, CancellationTokenSource caller)
    {
        if (canceled)
        {
            caller.Cancel();
        }
    }

    /// <summary>Checks the actual retained input and output stage while final publication remains unchanged.</summary>
    /// <param name="input">The exact prepared decoder input.</param>
    /// <param name="stage">The exact transactional output stage.</param>
    /// <param name="destination">The previous final output.</param>
    private static void AssertRetained(string? input, string? stage, string destination)
    {
        Assert.NotNull(input);
        Assert.NotNull(stage);
        Assert.True(File.Exists(input));
        Assert.True(File.Exists(stage));
        Assert.NotEqual(destination, stage);
        Assert.Equal(_previousOutput, File.ReadAllBytes(destination));
    }

    /// <summary>Checks failed or pending retirement, then verifies one successful drain releases both owned files.</summary>
    /// <param name="actual">The original conversion exception.</param>
    /// <param name="expected">The exact expected exception instance.</param>
    /// <param name="process">The simulated unfinished process owner.</param>
    /// <param name="drain">Permits child retirement only after lifetime assertions.</param>
    /// <param name="retirementFailure">The exact optional first retirement failure.</param>
    /// <param name="failFirst">Whether the first attempt must fail instead of remaining pending.</param>
    /// <param name="input">The observed exact decoder input path.</param>
    /// <param name="stage">The observed exact output stage path.</param>
    /// <param name="destination">The previous final output path.</param>
    /// <param name="inputDataKey">The converter's diagnostic key for its retained input path.</param>
    /// <param name="token">The independent test timeout and file-read token.</param>
    /// <returns>Completion after ordered, idempotent retirement.</returns>
    private static async Task AssertRetirementAsync(Exception? actual, Exception expected,
        AudioConversionRetirementTestOwner process, TaskCompletionSource drain, Exception? retirementFailure,
        bool failFirst, string? input, string? stage, string destination, string inputDataKey, CancellationToken token)
    {
        var retirement = actual?.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable;
        Task? pending = null;
        try
        {
            Assert.NotNull(actual);
            Assert.Same(expected, actual);
            Assert.NotNull(retirement);
            Assert.NotSame(process, retirement);
            Assert.Equal(stage, actual.Data[StrictFfmpegAudioConverter.StagedOutputPathDataKey]);
            Assert.Equal(input, actual.Data[inputDataKey]);
            AssertRetained(input, stage, destination);
            Assert.Equal(0, process.Completions);
            if (failFirst)
            {
                var failed = await Record.ExceptionAsync(async () =>
                {
                    await retirement.DisposeAsync();
                });
                Assert.Same(retirementFailure, failed);
                Assert.Equal(1, process.Attempts);
                AssertRetained(input, stage, destination);
            }
            else
            {
                pending = retirement.DisposeAsync().AsTask();
                await process.AttemptStarted.WaitAsync(TimeSpan.FromSeconds(10), token);
                Assert.False(pending.IsCompleted);
                AssertRetained(input, stage, destination);
            }
        }
        finally
        {
            drain.TrySetResult();
            if (pending is not null)
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(10), token);
            }
            if (retirement is not null)
            {
                var cleanup = await Record.ExceptionAsync(async () =>
                {
                    await retirement.DisposeAsync();
                });
                if (ReferenceEquals(cleanup, retirementFailure) && cleanup is not null)
                {
                    await retirement.DisposeAsync();
                }
                else
                {
                    Assert.Null(cleanup);
                }
            }
        }
        Assert.Equal(failFirst ? 2 : 1, process.Attempts);
        Assert.Equal(1, process.Completions);
        Assert.False(File.Exists(stage));
        Assert.False(File.Exists(input));
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.Equal(1, process.Completions);
        var directory = Path.GetDirectoryName(destination);
        Assert.NotNull(directory);
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory)));
    }
}
