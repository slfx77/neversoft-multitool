// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises the legacy progress interpretation independently of process scheduling and diagnostic chunk sizes.</summary>
public sealed class SfdConversionProgressTests
{
    private static readonly double[] FirstLineProgress = [0.125];
    private static readonly double[] DelimitedLineProgress = [0.125, 0.25, 0.375];
    private static readonly double[] FinalLineProgress = [0.125, 0.25, 0.375, 0.5];
    private static readonly double[] FirstMatchProgress = [0.125, 0.25];

    /// <summary>Every two-chunk split and individual-character delivery preserve the complete timestamp until EOF.</summary>
    /// <returns>Completion after each independent parser reports exactly once.</returns>
    [Fact]
    public async Task EveryChunkSplitPreservesTheTimestampUntilEof()
    {
        const string line = "frame=7 time=01:02:03.45 bitrate=N/A";
        const double expected = 3723.45 / 8000;
        for (var split = 0; split <= line.Length; split++)
        {
            var reports = new List<double>();
            var parser = new SfdConversionProgress(8000, new VideoConversionProgress(reports.Add));
            await parser.ConsumeAsync(line.AsMemory(0, split), TestContext.Current.CancellationToken);
            Assert.Empty(reports);
            await parser.ConsumeAsync(line.AsMemory(split), TestContext.Current.CancellationToken);
            Assert.Empty(reports);
            await CompleteParserAsync(parser, TestContext.Current.CancellationToken);
            Assert.Equal(expected, Assert.Single(reports));
            await CompleteParserAsync(parser, TestContext.Current.CancellationToken);
            Assert.Single(reports);
        }

        var characterReports = new List<double>();
        var characterParser = new SfdConversionProgress(8000, new VideoConversionProgress(characterReports.Add));
        for (var index = 0; index < line.Length; index++)
        {
            await characterParser.ConsumeAsync(line.AsMemory(index, 1), TestContext.Current.CancellationToken);
        }
        await CompleteParserAsync(characterParser, TestContext.Current.CancellationToken);
        Assert.Equal(expected, Assert.Single(characterReports));
    }

    /// <summary>Mixed CR, LF, split CRLF, empty lines and final unterminated content retain StreamReader reporting boundaries.</summary>
    /// <returns>Completion after four independently delimited timestamp reports.</returns>
    [Fact]
    public async Task MixedLineEndingsAndFinalContentKeepTheirReportingBoundaries()
    {
        var reports = new List<double>();
        var parser = new SfdConversionProgress(10, new VideoConversionProgress(reports.Add));
        await parser.ConsumeAsync("\r\ntime=00:00:01.25\r".AsMemory(), TestContext.Current.CancellationToken);
        Assert.Equal(FirstLineProgress, reports);
        await parser.ConsumeAsync("\n\ntime=00:00:02.50\n\rtime=00:00:03.75\rtime=00:00:05.00".AsMemory(),
            TestContext.Current.CancellationToken);
        Assert.Equal(DelimitedLineProgress, reports);
        await CompleteParserAsync(parser, TestContext.Current.CancellationToken);
        Assert.Equal(FinalLineProgress, reports);
    }

    /// <summary>The first case-sensitive match wins on each line, including the old pattern's partial extra-digit match.</summary>
    /// <returns>Completion after malformed candidates and later duplicate timestamps have been ignored.</returns>
    [Fact]
    public async Task FirstMatchPerLinePreservesCaseAndPartialExtraDigitRules()
    {
        var reports = new List<double>();
        var parser = new SfdConversionProgress(10, new VideoConversionProgress(reports.Add));
        await parser.ConsumeAsync(("Time=00:00:09.00 time=0:00:08.00 time=00:00:01.259 time=00:00:08.00\n" +
            "time=00:00:02.50 time=00:00:00.00\n").AsMemory(), TestContext.Current.CancellationToken);
        await CompleteParserAsync(parser, TestContext.Current.CancellationToken);
        Assert.Equal(FirstMatchProgress, reports);
    }

    /// <summary>A diagnostic line longer than the retained error budget still yields its later first timestamp.</summary>
    /// <returns>Completion after more than one MiB of irrelevant characters and one final report.</returns>
    [Fact]
    public async Task LongIrrelevantPrefixDoesNotHideALaterTimestamp()
    {
        var reports = new List<double>();
        var parser = new SfdConversionProgress(5, new VideoConversionProgress(reports.Add));
        var block = new string('x', 4096).AsMemory();
        for (var index = 0; index < 257; index++)
        {
            await parser.ConsumeAsync(block, TestContext.Current.CancellationToken);
        }
        Assert.Empty(reports);
        await parser.ConsumeAsync("time=00:00:01.25".AsMemory(), TestContext.Current.CancellationToken);
        Assert.Empty(reports);
        await CompleteParserAsync(parser, TestContext.Current.CancellationToken);
        Assert.Equal(0.25, Assert.Single(reports));
    }

    /// <summary>Known-duration reports retain upper saturation and the original nonfinite-duration arithmetic.</summary>
    /// <param name="duration">The unchanged caller duration, including values accepted by the former reader.</param>
    /// <param name="expected">The fraction expected from the existing arithmetic and upper bound.</param>
    /// <returns>Completion after one newline-terminated report.</returns>
    [Theory]
    [InlineData(0.5, 1.0)]
    [InlineData(double.PositiveInfinity, 0.0)]
    [InlineData(double.NaN, double.NaN)]
    public async Task DurationArithmeticKeepsSaturationAndNonfiniteValues(double duration, double expected)
    {
        var reports = new List<double>();
        var parser = new SfdConversionProgress(duration, new VideoConversionProgress(reports.Add));
        await parser.ConsumeAsync("time=00:00:01.25\n".AsMemory(), TestContext.Current.CancellationToken);
        Assert.Equal(expected, Assert.Single(reports));
    }

    /// <summary>Unknown duration or absent observers suppress parsing while both callbacks still honor cancellation.</summary>
    /// <param name="duration">A known or nonpositive duration.</param>
    /// <param name="missingObserver">Whether progress reporting was omitted by the caller.</param>
    /// <returns>Completion after normal suppression and exact-token cancellation checks.</returns>
    [Theory]
    [InlineData(0.0, false)]
    [InlineData(-1.0, false)]
    [InlineData(10.0, true)]
    public async Task DisabledReportingStillHonorsCancellation(double duration, bool missingObserver)
    {
        var reports = new List<double>();
        var parser = new SfdConversionProgress(duration, missingObserver ? null : new VideoConversionProgress(reports.Add));
        await parser.ConsumeAsync("time=00:00:01.25\n".AsMemory(), TestContext.Current.CancellationToken);
        await CompleteParserAsync(parser, TestContext.Current.CancellationToken);
        Assert.Empty(reports);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var consumeFailure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            parser.ConsumeAsync(ReadOnlyMemory<char>.Empty, cancellation.Token).AsTask());
        var completeFailure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CompleteParserAsync(parser, cancellation.Token));
        Assert.Equal(cancellation.Token, consumeFailure.CancellationToken);
        Assert.Equal(cancellation.Token, completeFailure.CancellationToken);
    }

    /// <summary>Cancellation dispatched by a synchronous observer prevents later lines in the same chunk from reporting.</summary>
    /// <returns>Completion after the exact callback token has interrupted further consumption.</returns>
    [Fact]
    public async Task ObserverCancellationStopsLaterLinesWithTheOriginalToken()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var reports = new List<double>();
        var parser = new SfdConversionProgress(10, new VideoConversionProgress(value =>
        {
            reports.Add(value);
            cancellation.Cancel(); // The synchronous observer must cancel before the parser considers another character.
        }));
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            parser.ConsumeAsync("time=00:00:01.25\ntime=00:00:02.50\n".AsMemory(), cancellation.Token).AsTask());
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0.125, Assert.Single(reports));
    }

    /// <summary>Inline observer errors propagate as the exact original object at a delimiter or final EOF.</summary>
    /// <param name="atEof">Whether the timestamp line has no terminating newline.</param>
    /// <returns>Completion after the original error is observed without another report.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ObserverFailureEscapesAtItsOriginalLineBoundary(bool atEof)
    {
        var expected = new IOException("The progress observer rejected this timestamp.");
        var calls = 0;
        var parser = new SfdConversionProgress(10, new VideoConversionProgress(_ =>
        {
            calls++;
            throw expected;
        }));
        await parser.ConsumeAsync("time=00:00:01.25".AsMemory(), TestContext.Current.CancellationToken);
        Assert.Equal(0, calls);
        var failure = atEof
            ? await Assert.ThrowsAsync<IOException>(() => CompleteParserAsync(parser, TestContext.Current.CancellationToken))
            : await Assert.ThrowsAsync<IOException>(() => parser.ConsumeAsync("\n".AsMemory(), TestContext.Current.CancellationToken).AsTask());
        Assert.Same(expected, failure);
        Assert.Equal(1, calls);
        await CompleteParserAsync(parser, TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
    }

    /// <summary>Unicode regex digit matches retain the original invariant numeric failure only when their line completes.</summary>
    /// <returns>Completion after a matching but unparseable first timestamp is rejected at EOF.</returns>
    [Fact]
    public async Task UnicodeDigitMatchKeepsTheOriginalNumericFailureBoundary()
    {
        var reports = new List<double>();
        var parser = new SfdConversionProgress(10, new VideoConversionProgress(reports.Add));
        await parser.ConsumeAsync("time=\u0660\u0660:00:01.25".AsMemory(), TestContext.Current.CancellationToken);
        Assert.Empty(reports);
        await Assert.ThrowsAsync<FormatException>(() => CompleteParserAsync(parser, TestContext.Current.CancellationToken));
        Assert.Empty(reports);
    }

    /// <summary>Consumes one newly returned completion ValueTask per invocation, allowing explicit EOF retries without reusing a ValueTask.</summary>
    /// <param name="parser">The retained parser being completed again after an earlier independent completion.</param>
    /// <param name="cancellationToken">The exact token for this completion attempt.</param>
    /// <returns>The task observing only this fresh completion operation and its original failure.</returns>
    private static async Task CompleteParserAsync(SfdConversionProgress parser, CancellationToken cancellationToken)
        => await parser.CompleteAsync(cancellationToken);
}
