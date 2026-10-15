// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks bounded DSP source capture, original output guards and retained input retirement through the portable operation.</summary>
public sealed class WiiDspSourceStreamingTests
{
    /// <summary>Both original cursor types complete one bounded capture and publish independently known PCM without materialization.</summary>
    /// <param name="seekable">Whether the original source exposes seek and length metadata.</param>
    /// <returns>Completion after the real DSP operation publishes the expected WAV and closes only its input cursor.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceCapturePreservesExactPcmAndBorrowedOwner(bool seekable)
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = WiiDspStreamingFixture.BuildTransitions(out var expectedPcm);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 7, seekable: seekable);
        using var source = new WavePassThroughTestSource("original", () => cursor);

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, source.EntryName, "DSP", output.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        var destination = Path.Combine(output.Path, "planned.wav");
        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expectedPcm),
            await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output.Path)));
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Multi-chunk encoded-copy protection remains exact and ordinary unequal output still receives the full WAV.</summary>
    /// <param name="encodedCopy">Whether the existing output is byte-identical to the captured original.</param>
    /// <returns>Completion after copy protection or publication without leaving a partial staging file.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EncodedCopyComparisonPreservesOutputPolicyAndDecoderPosition(bool encodedCopy)
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = WiiDspStreamingFixture.BuildRepeated(150000);
        var existing = bytes.ToArray();
        if (!encodedCopy)
        {
            existing[^1] ^= 1;
        }
        var destination = Path.Combine(output.Path, "planned.wav");
        await File.WriteAllBytesAsync(destination, existing, TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 997, seekable: false);
        using var source = new WavePassThroughTestSource("original", () => cursor);

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, source.EntryName, "DSP", output.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.Equal(!encodedCopy, result.Success);
        Assert.False(result.Skipped);
        if (encodedCopy)
        {
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal("DSP output aliases an encoded input byte copy.", result.ErrorMessage);
            Assert.Equal(existing, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        }
        else
        {
            var expectedPcm = new short[150000];
            Array.Fill(expectedPcm, (short)1);
            Assert.Equal(1, result.SamplesWritten);
            Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expectedPcm),
                await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        }
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output.Path)));
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Ordinary source I/O remains a result while failed cursor retirement retains its exact prerequisite for retry before decoding.</summary>
    /// <param name="closeFails">Whether capture failure is followed by an independently failed input close.</param>
    /// <returns>Completion after the original result policy or explicit retry of the marked original cursor.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaptureFailurePreservesResultPolicyAndRetryableRetirement(bool closeFails)
    {
        using var output = new AudioConversionTestDirectory();
        var readFailure = new IOException("Original DSP source read failed.");
        var closeFailure = new IOException("Original DSP input close failed.");
        using var cursor = new AudioRetirementTestStream([])
        {
            ReadFailure = readFailure,
            CloseFailure = closeFailure,
            CloseFailuresRemaining = closeFails ? 1 : 0
        };
        using var source = new WavePassThroughTestSource("invalid", () => cursor);
        var operation = new AudioConversionOperation();
        var request = new AudioConversionRequest(source, source.EntryName, "DSP", output.Path, "planned");

        if (closeFails)
        {
            var actual = await Assert.ThrowsAsync<IOException>(() =>
                operation.ExecuteAsync(request, TestContext.Current.CancellationToken));
            Assert.Same(closeFailure, actual);
            Assert.Same(readFailure, actual.Data["AudioSourceInput.InputPreparationFailure"]);
            Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
            Assert.False(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
            var retirement = AudioSourceInput.GetRetirement(actual);
            Assert.NotNull(retirement);
            Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));
            await retirement.DisposeAsync();
            Assert.True(cursor.Closed);
            Assert.Equal(2, cursor.DisposeAttempts);
        }
        else
        {
            var result = await operation.ExecuteAsync(request, TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.False(result.Skipped);
            Assert.Equal(0, result.SamplesWritten);
            Assert.Equal(readFailure.Message, result.ErrorMessage);
            Assert.True(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
        }
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during bounded capture retains the caller's token and never admits the DSP decoder or output transaction.</summary>
    /// <returns>Completion after canceled input capture has closed its cursor and left the prior output untouched.</returns>
    [Fact]
    public async Task CaptureCancellationPreservesTokenAndExistingOutput()
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = WiiDspStreamingFixture.BuildRepeated(150000);
        var destination = Path.Combine(output.Path, "planned.wav");
        byte[] existing = [4, 3, 2, 1];
        await File.WriteAllBytesAsync(destination, existing, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task? canceled = null;
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 997, seekable: false)
        {
            AfterRead = _ => canceled = cancellation.CancelAsync()
        };
        using var source = new WavePassThroughTestSource("original", () => cursor);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AudioConversionOperation().ExecuteAsync(
                new AudioConversionRequest(source, source.EntryName, "DSP", output.Path, "planned"),
                cancellation.Token));

        Assert.NotNull(canceled);
        await canceled;
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.InRange(cursor.BytesRead, 1, 997);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(existing, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output.Path)));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }
}
