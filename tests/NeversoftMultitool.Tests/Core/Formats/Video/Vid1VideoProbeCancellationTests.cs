using NeversoftMultitool.Core.Formats.Vid1;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises the actual VID1 probe's cancellation boundary without clocks, native playback or encoders.</summary>
public sealed class Vid1VideoProbeCancellationTests
{
    /// <summary>A canceled path probe does not turn missing-input admission into an ordinary false result.</summary>
    /// <param name="useTryProbe">Whether to invoke the internal result-and-diagnostic entry point.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCanceledPathProbeThrowsOriginalToken(bool useTryProbe)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var absentPath = Path.GetFullPath(Path.Combine("TestOutput", $"nmt-vid-probe-{Guid.NewGuid():N}", "absent.vid"));

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            if (useTryProbe)
            {
                Vid1VideoConverter.TryProbe(absentPath, out _, out _, cancellation.Token);
            }
            else
            {
                Vid1VideoConverter.Probe(absentPath, cancellation.Token);
            }
        });

        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    /// <summary>A canceled borrowed probe performs no reads and does not retire its caller's stream.</summary>
    [Fact]
    public void PreCanceledBorrowedProbeLeavesSourceUntouched()
    {
        using var input = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1());
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            Vid1VideoConverter.TryProbe(input, "movie.vid", out _, out _, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, input.BytesRead);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Cancellation inside either real indexing pass propagates and permits a later retry on the same source.</summary>
    /// <param name="duringAudio">Whether to cancel when audio admission restarts at the original root chunk.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BorrowedProbeCancellationDuringEitherPassCanBeRetried(bool duringAudio)
    {
        using var input = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1()) { MaximumRead = 3 };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var readCalls = 0;
        var rootReads = 0;
        input.BeforeRead = () =>
        {
            readCalls++;
            if (input.Position == 0)
            {
                rootReads++;
            }
            if (duringAudio ? rootReads == 2 : readCalls == 2)
            {
                cancellation.Cancel();
            }
        };

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            Vid1VideoConverter.TryProbe(input, "movie.vid", out _, out _, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(duringAudio ? 2 : 1, rootReads);
        Assert.True(readCalls >= 2);
        Assert.False(input.WasDisposed);
        input.BeforeRead = null;
        Assert.True(Vid1VideoConverter.TryProbe(input, "movie.vid", out var probe, out var diagnostic,
            TestContext.Current.CancellationToken), diagnostic);
        Assert.NotNull(probe);
        Assert.Equal(1, probe.FrameCount);
        Assert.False(probe.HasAudio);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Read faults and unrelated cancellation retain the legacy false-and-diagnostic contract.</summary>
    /// <param name="foreignCancellation">Whether the source throws a cancellation unrelated to the probe's token.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BorrowedProbeKeepsUncanceledReadFailureBoundary(bool foreignCancellation)
    {
        using var input = new Vid1PosterTestStream(Vid1VideoTestBuilder.CreateVideoVid1());
        using var foreign = new CancellationTokenSource();
        foreign.Cancel();
        const string failureMessage = "Synthetic VID1 source failure.";
        input.BeforeRead = () =>
        {
            if (foreignCancellation)
            {
                throw new OperationCanceledException(failureMessage, foreign.Token);
            }
            throw new IOException(failureMessage);
        };

        var success = Vid1VideoConverter.TryProbe(input, "movie.vid", out var probe, out var diagnostic,
            CancellationToken.None);

        Assert.False(success);
        Assert.Null(probe);
        Assert.Equal(failureMessage, diagnostic);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Successful old and token-bearing path routes retain the same complete video metadata.</summary>
    [Fact]
    public void PathProbeWithTokenKeepsExistingMetadata()
    {
        var path = Path.GetFullPath(Path.Combine("TestOutput", $"nmt-vid-probe-{Guid.NewGuid():N}.vid"));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Vid1VideoTestBuilder.CreateVideoVid1(320, 240, 30, 1));
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
#pragma warning disable xUnit1051 // This compatibility assertion must invoke the original no-token Probe signature.
            var original = Vid1VideoConverter.Probe(path);
#pragma warning restore xUnit1051
            var tokenized = Vid1VideoConverter.Probe(path, TestContext.Current.CancellationToken);

            Assert.NotNull(original);
            Assert.NotNull(tokenized);
            Assert.Equal(original.Duration, tokenized.Duration);
            Assert.Equal(original.Width, tokenized.Width);
            Assert.Equal(original.Height, tokenized.Height);
            Assert.Equal(original.FrameCount, tokenized.FrameCount);
            Assert.Equal(original.FrameRate, tokenized.FrameRate);
            Assert.Equal(original.Variant, tokenized.Variant);
            Assert.Equal(original.FileSize, tokenized.FileSize);
            Assert.Equal(original.HasAudio, tokenized.HasAudio);
            Assert.Equal(original.AudioSampleRate, tokenized.AudioSampleRate);
            Assert.Equal(original.AudioChannels, tokenized.AudioChannels);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>Malformed and missing physical inputs keep both original no-token signatures and their diagnostics.</summary>
    /// <param name="writeMalformedInput">Whether to create malformed bytes instead of leaving the path absent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PathProbeKeepsDefaultInputFailureBehavior(bool writeMalformedInput)
    {
        var path = Path.GetFullPath(Path.Combine("TestOutput", $"nmt-vid-probe-{Guid.NewGuid():N}.vid"));
        try
        {
            if (writeMalformedInput)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, [0, 1, 2, 3]);
            }
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
#pragma warning disable xUnit1051 // This compatibility assertion must invoke the original no-token Probe signature.
            Assert.Null(Vid1VideoConverter.Probe(path));
#pragma warning restore xUnit1051
            Assert.Null(Vid1VideoConverter.Probe(path, TestContext.Current.CancellationToken));
#pragma warning disable xUnit1051 // This compatibility assertion must invoke the original no-token TryProbe signature.
            Assert.False(Vid1VideoConverter.TryProbe(path, out var original, out var originalDiagnostic));
#pragma warning restore xUnit1051
            Assert.False(Vid1VideoConverter.TryProbe(path, out var tokenized, out var tokenDiagnostic,
                TestContext.Current.CancellationToken));
            Assert.Null(original);
            Assert.Null(tokenized);
            Assert.NotEmpty(originalDiagnostic);
            Assert.Equal(originalDiagnostic, tokenDiagnostic);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
