using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies original-source PCM metadata without payload arrays, storage or invented forward-only durations.</summary>
public sealed class XboxPcmSourceProbeTests
{
    /// <summary>A large seekable source exposes only its header and exact complete-block timeline.</summary>
    [Fact]
    public void LargeSeekableProbeReadsOnlyHeaderAndBorrowsSource()
    {
        using var cursor = new XboxPcmBlockTestStream(1000000, 2) { RejectBodyReads = true };
        using var source = new WavePassThroughTestSource("large.pcm", () => cursor);

        var result = XboxPcmDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(22050, result.SampleRate);
        Assert.Equal(2, result.Channels);
        Assert.Equal(1000000L * 64 / 22050.0, result.DurationSeconds);
        Assert.Equal(0, cursor.BodyReadAttempts);
        Assert.InRange(cursor.BytesRead, 1, 48);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Short forward reads establish only the actual declared data extent and stop without scanning later bytes.</summary>
    /// <param name="declaredDataLength">The header extent, which may exceed or precede actual encoded bytes.</param>
    /// <param name="expectedBlocks">Complete stereo blocks available within that verified extent.</param>
    [Theory]
    [InlineData(233U, 3)]
    [InlineData(360U, 3)]
    [InlineData(73U, 1)]
    public void ForwardProbeClampsActualExtentWithoutSnapshot(uint declaredDataLength, int expectedBlocks)
    {
        using var cursor = new XboxPcmBlockTestStream(3, 2, seekable: false, tailBytes: 17);
        BinaryPrimitives.WriteUInt32LittleEndian(cursor.Header.AsSpan(4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(cursor.Header.AsSpan(44), declaredDataLength);
        using var source = new WavePassThroughTestSource("forward.pcm", () => cursor);

        var result = XboxPcmDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(2, result.Channels);
        Assert.Equal(expectedBlocks * 64 / 22050.0, result.DurationSeconds);
        Assert.Equal(48L + Math.Min(declaredDataLength, 233U), cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Structural and unsupported-format failures remain unknown metadata without reading encoded bodies.</summary>
    /// <param name="field">The independently corrupted header field.</param>
    [Theory]
    [InlineData("format-size")]
    [InlineData("tag")]
    [InlineData("alignment")]
    public void MalformedHeaderReturnsUnknownMetadata(string field)
    {
        using var cursor = new XboxPcmBlockTestStream(2) { RejectBodyReads = true };
        switch (field)
        {
            case "format-size": BinaryPrimitives.WriteUInt32LittleEndian(cursor.Header.AsSpan(16), 15); break;
            case "tag": BinaryPrimitives.WriteUInt16LittleEndian(cursor.Header.AsSpan(20), 1); break;
            case "alignment": BinaryPrimitives.WriteUInt16LittleEndian(cursor.Header.AsSpan(32), 35); break;
        }
        using var source = new WavePassThroughTestSource("unsupported.pcm", () => cursor);

        Assert.Null(XboxPcmDecoder.ProbeSource(source, TestContext.Current.CancellationToken));

        Assert.Equal(0, cursor.BodyReadAttempts);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
    }

    /// <summary>Cancellation before opening or during a header read preserves the original token and closes admitted cursors.</summary>
    /// <param name="beforeOpen">Whether the request is already canceled before source admission.</param>
    /// <returns>Completion after cancellation and source-access assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledProbePreservesTokenAndAdmittedCursor(bool beforeOpen)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new XboxPcmBlockTestStream(2) { AfterRead = cancellation.Cancel };
        using var source = new WavePassThroughTestSource("canceled.pcm", () => cursor);
        if (beforeOpen)
        {
            await cancellation.CancelAsync();
        }

        var actual = Assert.Throws<OperationCanceledException>(() =>
        {
            _ = XboxPcmDecoder.ProbeSource(source, cancellation.Token);
        });

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(beforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(!beforeOpen, cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>An actual original header-read failure cannot be reduced to unsupported metadata.</summary>
    [Fact]
    public void OriginalReadFailureRetainsIdentityAndClosesCursor()
    {
        var failure = new IOException("Original PCM metadata source failed.");
        using var cursor = new XboxPcmBlockTestStream(2) { AfterRead = () => throw failure };
        using var source = new WavePassThroughTestSource("failed.pcm", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
        {
            _ = XboxPcmDecoder.ProbeSource(source, TestContext.Current.CancellationToken);
        });

        Assert.Same(failure, actual);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Failed cursor closure retains completed metadata and prevents caller-lease release until explicit retry succeeds.</summary>
    /// <returns>Completion after one unsuccessful retained-owner retry and ordered successful retirement.</returns>
    [Fact]
    public async Task FailedCloseRetainsProbeBeforeCallerLease()
    {
        var failure = new IOException("PCM probe cursor is still held.");
        using var cursor = new XboxPcmBlockTestStream(2) { CloseFailure = failure, CloseFailuresRemaining = 2 };
        using var source = new WavePassThroughTestSource("owned.pcm", () => cursor);
        var lease = new AssetInputRetirementFixture("lease", []);

        var actual = Assert.Throws<IOException>(() =>
        {
            _ = XboxPcmDecoder.ProbeSource(source, TestContext.Current.CancellationToken);
        });

        Assert.Same(failure, actual);
        var metadata = Assert.IsType<XboxPcmProbeResult>(actual.Data["AudioSourceInput.OperationResult"]);
        Assert.Equal(128 / 22050.0, metadata.DurationSeconds);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        var owner = new MediaInputOwner(retirement, new ExploreArchiveOwner(lease));
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => owner.DisposeAsync().AsTask()));
        Assert.False(cursor.Closed);
        Assert.Equal(0, lease.Attempts);
        await owner.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(1, lease.SuccessfulDisposals);
        Assert.False(source.Disposed);
    }

    /// <summary>The existing byte probe and duration facade retain independently known mono and stereo frame counts.</summary>
    /// <param name="channels">The authored channel count.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ByteProbeAndSourceDurationKeepKnownFrames(int channels)
    {
        var bytes = SmallBytes(channels);
        var original = XboxPcmDecoder.Probe(bytes);
        using var cursor = new MemoryStream(bytes, writable: false);
        using var source = new WavePassThroughTestSource("known.pcm", () => cursor);

        var duration = AudioDurationProbe.ProbePcm(source, TestContext.Current.CancellationToken);

        Assert.NotNull(original);
        Assert.Equal((double?)(128 / 22050.0), duration);
        Assert.Equal(original.DurationSeconds, duration);
        Assert.Equal(channels, original.Channels);
        Assert.Equal(0, source.Reads);
        Assert.False(cursor.CanRead);
        Assert.False(source.Disposed);
    }

    /// <summary>A seekable cursor's initial position bounds the asset independently of unrelated leading bytes.</summary>
    [Fact]
    public void InitialPositionRestrictsProbeToOriginalRange()
    {
        var bytes = SmallBytes(1);
        var prefix = "unrelated prefix"u8.ToArray();
        using var cursor = new MemoryStream([.. prefix, .. bytes], writable: false) { Position = prefix.Length };
        using var source = new WavePassThroughTestSource("positioned.pcm", () => cursor);

        var result = XboxPcmDecoder.ProbeSource(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(128 / 22050.0, result.DurationSeconds);
        Assert.Equal(0, source.Reads);
        Assert.False(cursor.CanRead);
        Assert.False(source.Disposed);
    }

    /// <summary>A declared block cannot provide duration when the actual forward-only payload ends one byte short.</summary>
    [Fact]
    public void TruncatedForwardBlockCannotInventDuration()
    {
        using var cursor = new XboxPcmBlockTestStream(0, seekable: false, tailBytes: 35);
        BinaryPrimitives.WriteUInt32LittleEndian(cursor.Header.AsSpan(44), 36);
        using var source = new WavePassThroughTestSource("truncated.pcm", () => cursor);

        Assert.Null(AudioDurationProbe.ProbePcm(source, TestContext.Current.CancellationToken));

        Assert.Equal(83, cursor.BytesRead);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Materializes only a small independent fixture for compatibility with the retained byte-probe API.</summary>
    /// <param name="channels">The authored mono or stereo lanes.</param>
    /// <returns>Two complete blocks inside the independently generated RIFF header.</returns>
    private static byte[] SmallBytes(int channels)
    {
        using var cursor = new XboxPcmBlockTestStream(2, channels);
        using var output = new MemoryStream();
        cursor.CopyTo(output);
        return output.ToArray();
    }
}
