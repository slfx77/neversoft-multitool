// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises real child stdin and encoder outcomes while retaining the existing STR frame decoder and progress rules.</summary>
public sealed class StrConverterRunnerTests
{
    private static readonly double[] ThreeFrameProgress = [1.0 / 3.0, 2.0 / 3.0, 1.0];
    private static readonly byte[] ExistingOutput = [7, 8, 9];

    /// <summary>Actual child stdin receives exact decoded RGB, black substitution and frame progress through literal filenames.</summary>
    /// <param name="corrupt">Whether the last frame requires the existing black-frame substitution.</param>
    /// <returns>Completion after independently captured stdin and borrowed source ownership are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealPipelinePreservesPixelsBlackCountsProgressAndLiteralPaths(bool corrupt)
    {
        using var fixture = new StrEncoderProcessFixture();
        using var cancellation = Watchdog();
        using var input = new StrObservedStream(StrPosterFixture.Video(3, brightOrdinal: 1,
            corruptOrdinal: corrupt ? 2 : -1)) { MaximumRead = 7 };
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: cancellation.Token);
        var metadata = reader.Scan(cancellation.Token);
        var reports = new List<double>();
        var command = fixture.LiteralCaptureCommand();
        var conversion = StrConverter.RunFfmpegPipelineAsync(command.Executable, command.Arguments, reader, metadata,
            fixture.OutputPath, new VideoConversionProgress(reports.Add), cancellationToken: cancellation.Token);
        try
        {
            await fixture.WaitReadyAsync(TestContext.Current.CancellationToken);
            fixture.Release();
            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(fixture.OutputPath, result.OutputPath);
            Assert.Equal(corrupt ? 1 : 0, result.BlackFramesSubstituted);
            var accepted = await File.ReadAllBytesAsync(fixture.CapturedInputPath, TestContext.Current.CancellationToken);
            Assert.Equal(3 * 16 * 16 * 3, accepted.Length);
            Assert.All(accepted.Take(768), value => Assert.Equal((byte)128, value));
            Assert.All(accepted.Skip(768).Take(768), value => Assert.Equal((byte)160, value));
            Assert.All(accepted.Skip(1536), value => Assert.Equal(corrupt ? (byte)0 : (byte)128, value));
            Assert.Equal(ThreeFrameProgress, reports);
            Assert.False(input.WasDisposed);
            Assert.InRange(input.MaximumRequest, 1, 2336);
            fixture.AssertExited();
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveAsync(conversion);
        }
    }

    /// <summary>An encoder that exits successfully before accepting all frames retains the existing normal early-pipe-close result.</summary>
    /// <returns>Completion after backpressure demonstrates fewer frames were accepted and the source remains borrowed.</returns>
    [Fact]
    public async Task SuccessfulEarlyPipeCloseDoesNotBecomeAConversionFailure()
    {
        using var fixture = new StrEncoderProcessFixture();
        using var cancellation = Watchdog();
        using var input = new StrObservedStream(LargeFrames());
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: cancellation.Token);
        var metadata = reader.Scan(cancellation.Token);
        var reports = new List<double>();
        var command = fixture.Command("exit 0;", "exit 0");
        var conversion = StrConverter.RunFfmpegPipelineAsync(command.Executable, command.Arguments, reader, metadata,
            fixture.OutputPath, new VideoConversionProgress(reports.Add), cancellationToken: cancellation.Token);
        try
        {
            await fixture.WaitReadyAsync(TestContext.Current.CancellationToken);
            fixture.Release();
            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(fixture.OutputPath, result.OutputPath);
            Assert.Equal(0, result.BlackFramesSubstituted);
            Assert.InRange(reports.Count, 0, 31);
            Assert.False(input.WasDisposed);
            fixture.AssertExited();
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveAsync(conversion);
        }
    }

    /// <summary>Unsuccessful exit retains the old last-line policy, including bare CR, empty and whitespace-only records.</summary>
    /// <param name="kind">The independent diagnostic sequence selected by the trusted shim.</param>
    /// <returns>Completion after the exact diagnostic result and unchanged caller-owned output are checked.</returns>
    [Theory]
    [InlineData("none")]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [InlineData("bare-cr")]
    [InlineData("trailing-empty")]
    public async Task NonzeroExitPreservesOriginalLastLineAndWhitespacePolicy(string kind)
    {
        using var fixture = new StrEncoderProcessFixture();
        using var cancellation = Watchdog();
        using var input = new StrObservedStream(StrPosterFixture.Video(1));
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: cancellation.Token);
        var metadata = reader.Scan(cancellation.Token);
        var diagnostic = kind switch
        {
            "none" => string.Empty,
            "empty" => "\n",
            "whitespace" => "first\n \t\r\n",
            "bare-cr" => "first\rsecond\r\nlast  \n",
            _ => "first\n\n"
        };
        var expected = kind switch
        {
            "none" => "ffmpeg exited with code 7",
            "empty" => OperatingSystem.IsWindows() ? string.Empty : "ffmpeg exited with code 7",
            "whitespace" => string.Empty,
            "bare-cr" => "last",
            _ => OperatingSystem.IsWindows() ? string.Empty : "first"
        };
        await File.WriteAllBytesAsync(fixture.OutputPath, ExistingOutput, TestContext.Current.CancellationToken);
        var command = fixture.Command($"[Console]::Error.Write('{StrEncoderProcessFixture.PowerShellQuote(diagnostic)}'); exit 7;",
            $"printf '%s' '{StrEncoderProcessFixture.ShellQuote(diagnostic)}' >&2; exit 7");
        var conversion = StrConverter.RunFfmpegPipelineAsync(command.Executable, command.Arguments, reader, metadata,
            fixture.OutputPath, cancellationToken: cancellation.Token);
        try
        {
            await fixture.WaitReadyAsync(TestContext.Current.CancellationToken);
            fixture.Release();
            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal(expected, result.ErrorMessage);
            Assert.Equal(ExistingOutput, await File.ReadAllBytesAsync(fixture.OutputPath, TestContext.Current.CancellationToken));
            Assert.False(input.WasDisposed);
            fixture.AssertExited();
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveAsync(conversion);
        }
    }

    /// <summary>Requested cancellation retains the existing Cancelled result and leaves borrowed source and output ownership with the caller.</summary>
    /// <returns>Completion after actual child cancellation and untouched output are verified.</returns>
    [Fact]
    public async Task CancellationStopsTheActualEncoderAndPreservesCallerOwnedOutput()
    {
        using var fixture = new StrEncoderProcessFixture();
        using var cancellation = Watchdog();
        using var input = new StrObservedStream(StrPosterFixture.Video(1));
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: cancellation.Token);
        var metadata = reader.Scan(cancellation.Token);
        await File.WriteAllBytesAsync(fixture.OutputPath, ExistingOutput, TestContext.Current.CancellationToken);
        var command = fixture.CaptureCommand(stayQuietAfterInput: true);
        var conversion = StrConverter.RunFfmpegPipelineAsync(command.Executable, command.Arguments, reader, metadata,
            fixture.OutputPath, cancellationToken: cancellation.Token);
        try
        {
            await fixture.WaitReadyAsync(TestContext.Current.CancellationToken);
            fixture.Release();
            await cancellation.CancelAsync();
            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal("Cancelled", result.ErrorMessage);
            Assert.False(input.WasDisposed);
            Assert.Equal(ExistingOutput, await File.ReadAllBytesAsync(fixture.OutputPath, TestContext.Current.CancellationToken));
            fixture.AssertExited();
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveAsync(conversion);
        }
    }

    /// <summary>The real frame producer's completion starts the chosen grace after startup, without another whole-run timer.</summary>
    /// <returns>Completion after an encoder which keeps stderr open exceeds the post-frame grace.</returns>
    [Fact]
    public async Task PostFrameTimeoutBeginsAfterActualFrameDelivery()
    {
        using var fixture = new StrEncoderProcessFixture();
        using var cancellation = Watchdog();
        using var input = new StrObservedStream(StrPosterFixture.Video(1));
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: cancellation.Token);
        var metadata = reader.Scan(cancellation.Token);
        var frameWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finishProducer = new ManualResetEventSlim();
        var command = fixture.CaptureCommand(stayQuietAfterInput: true);
        var conversion = StrConverter.RunFfmpegPipelineAsync(command.Executable, command.Arguments, reader, metadata,
            fixture.OutputPath, new VideoConversionProgress(_ =>
            {
                frameWritten.TrySetResult();
                Assert.True(finishProducer.Wait(TimeSpan.FromSeconds(20), cancellation.Token));
            }), completionGrace: TimeSpan.FromMilliseconds(300), cancellationToken: cancellation.Token);
        try
        {
            await fixture.WaitReadyAsync(TestContext.Current.CancellationToken);
            await frameWritten.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.False(conversion.IsCompleted);
            fixture.Release();
            finishProducer.Set();
            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal("ffmpeg timed out while completing conversion", result.ErrorMessage);
            Assert.False(input.WasDisposed);
            fixture.AssertExited();
        }
        finally
        {
            finishProducer.Set();
            await cancellation.CancelAsync();
            await ObserveAsync(conversion);
        }
    }

    /// <summary>An original payload-read or progress failure aborts real encoding without being reclassified as a bad decoded frame.</summary>
    /// <param name="sourceFailure">Whether the original I/O error comes from payload reads instead of progress reporting.</param>
    /// <returns>Completion after the original diagnostic and borrowed source are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OriginalSourceAndProgressErrorsDoNotBecomeBlackFrames(bool sourceFailure)
    {
        using var fixture = new StrEncoderProcessFixture();
        using var cancellation = Watchdog();
        using var input = new StrObservedStream(StrPosterFixture.Video(3));
        var reader = new StrStreamReader(input, posterProfile: false, cancellationToken: cancellation.Token);
        var metadata = reader.Scan(cancellation.Token);
        var expected = new IOException(sourceFailure ? "Original STR payload read failed." : "Original STR progress failed.");
        var failureEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFailure = new ManualResetEventSlim();
        void Fail()
        {
            failureEntered.TrySetResult();
            Assert.True(releaseFailure.Wait(TimeSpan.FromSeconds(20), cancellation.Token));
            throw expected;
        }
        if (sourceFailure)
        {
            input.AfterRead = () =>
            {
                if (input.Position % 2336 > 40)
                {
                    Fail();
                }
            };
        }
        var command = fixture.CaptureCommand();
        var conversion = StrConverter.RunFfmpegPipelineAsync(command.Executable, command.Arguments, reader, metadata,
            fixture.OutputPath, sourceFailure ? null : new VideoConversionProgress(_ => Fail()),
            cancellationToken: cancellation.Token);
        try
        {
            await fixture.WaitReadyAsync(TestContext.Current.CancellationToken);
            await failureEntered.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            fixture.Release();
            releaseFailure.Set();
            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal(expected.Message, result.ErrorMessage);
            Assert.Equal(0, result.BlackFramesSubstituted);
            Assert.False(input.WasDisposed);
            fixture.AssertExited();
        }
        finally
        {
            releaseFailure.Set();
            await cancellation.CancelAsync();
            await ObserveAsync(conversion);
        }
    }

    /// <summary>Builds enough valid RGB output to exceed an ordinary pipe buffer without a large encoded fixture.</summary>
    /// <returns>Thirty-two independent 128 by 128 frames, each encoded into one existing normalized sector.</returns>
    private static byte[] LargeFrames()
    {
        var sectors = new byte[32][];
        for (var index = 0; index < sectors.Length; index++)
        {
            sectors[index] = StrStreamTestFixture.Video((uint)index, value: 0, width: 128, height: 128);
            StrPosterFixture.Frame(width: 128, height: 128).CopyTo(sectors[index], 40);
        }
        return StrStreamTestFixture.Join(sectors);
    }

    /// <summary>Observes one original conversion task during teardown without starting another encoder.</summary>
    /// <param name="conversion">The task already owning all decoder and pipe work.</param>
    /// <returns>Completion after bounded observation and any already marked retirement attempt.</returns>
    private static async Task ObserveAsync(Task<SfdConvertResult> conversion)
    {
        try
        {
            await conversion.WaitAsync(TimeSpan.FromSeconds(15), CancellationToken.None);
        }
        catch (Exception failure)
        {
            if (VideoConversionOperation.GetRetirement(failure) is { } owner)
            {
                await owner.DisposeAsync();
            }
        }
    }

    /// <summary>Bounds test orchestration independently of the production post-frame completion policy.</summary>
    /// <returns>A caller-owned cancellation source linked to the test runner.</returns>
    private static CancellationTokenSource Watchdog()
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(45));
        return cancellation;
    }
}
