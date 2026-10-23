// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Checks actual loose-file NDS discovery and its bounded, borrowed-source admission facade.</summary>
public sealed class FormatProbeNdsAudioTests
{
    /// <summary>The public physical-file facade preserves each original supported label and its source bytes.</summary>
    /// <param name="format">The authored content and dispatch extension.</param>
    /// <param name="expectedLabel">The independent existing support label.</param>
    [Theory]
    [InlineData("SWAV", "Nitro SWAV")]
    [InlineData("STRM", "Nitro STRM")]
    [InlineData("HWAS", "Neversoft DS HWAS")]
    public void PhysicalFacadePreservesSupportedLabels(string format, string expectedLabel)
    {
        var bytes = NdsAudioSourceProbeTests.BuildFixture(format, 2, 2);
        var path = FormatProbeTestHelper.CreateTempFile("." + format.ToLowerInvariant(), bytes);
        try
        {
            var actual = FormatProbe.ProbeAudio(path);

            Assert.Equal(FormatProbe.FormatSupport.Supported, actual.Support);
            Assert.Equal(expectedLabel, actual.FormatName);
            Assert.Null(actual.UnsupportedReason);
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Discovery reads only metadata even above the former array-size ceiling and rejects byte materialization.</summary>
    /// <param name="format">The content signature; the source name deliberately has an unrelated extension.</param>
    /// <param name="expectedLabel">The independent original support label.</param>
    /// <param name="payloadOffset">The first byte no header read is permitted to consume.</param>
    [Theory]
    [InlineData("SWAV", "Nitro SWAV", 4116)]
    [InlineData("STRM", "Nitro STRM", 4096)]
    [InlineData("HWAS", "Neversoft DS HWAS", 512)]
    public void SourceDiscoveryReadsOnlyHeadersBeyondArrayCeiling(string format, string expectedLabel,
        int payloadOffset)
    {
        var bytes = NdsAudioSourceProbeTests.BuildFixture(format, 2, 2);
        var declaredLength = (long)Array.MaxLength + 4096;
        if (format == "HWAS")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), checked((uint)(declaredLength - 512)));
        }
        using var cursor = new LatePlatformAudioTestStream(bytes,
            allowRead: (position, count) => position + count <= payloadOffset)
        {
            DeclaredLength = declaredLength
        };
        using var source = new WavePassThroughTestSource("renamed.bin", () => cursor);

        var actual = FormatProbeAudio.ProbeNintendoDsSource(source, TestContext.Current.CancellationToken);

        Assert.Equal(FormatProbe.FormatSupport.Supported, actual.Support);
        Assert.Equal(expectedLabel, actual.FormatName);
        Assert.Null(actual.UnsupportedReason);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.InRange(cursor.BytesRead, 512L, 580L);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 512);
        Assert.Equal(0, cursor.MetadataReads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
    }

    /// <summary>Malformed authored metadata retains the original unsupported diagnostic instead of decoding payloads.</summary>
    /// <param name="format">The container whose authored sample rate is invalid.</param>
    [Theory]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    [InlineData("HWAS")]
    public void MalformedMetadataRetainsUnsupportedDiagnostic(string format)
    {
        var bytes = NdsAudioSourceProbeTests.BuildFixture(format, 2, 2);
        var rateOffset = format switch { "SWAV" => 4106, "STRM" => 28, _ => 8 };
        bytes.AsSpan(rateOffset, format == "HWAS" ? 4 : 2).Clear();
        using var cursor = new LatePlatformAudioTestStream(bytes);
        using var source = new WavePassThroughTestSource("invalid.dat", () => cursor);

        var actual = FormatProbeAudio.ProbeNintendoDsSource(source, TestContext.Current.CancellationToken);

        AssertUnsupportedNds(actual);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Foreign short content keeps the same unsupported result while retiring only its opened cursor.</summary>
    [Fact]
    public void ForeignContentRetainsUnsupportedDiagnostic()
    {
        using var cursor = new LatePlatformAudioTestStream([1, 2, 3, 4]);
        using var source = new WavePassThroughTestSource("foreign.hwas", () => cursor);

        var actual = FormatProbeAudio.ProbeNintendoDsSource(source, TestContext.Current.CancellationToken);

        AssertUnsupportedNds(actual);
        Assert.True(cursor.Closed);
        Assert.Equal(4L, cursor.BytesRead);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The scan token survives cancellation before opening or during a fragmented metadata read.</summary>
    /// <param name="beforeOpen">Whether cancellation happens before the source admission boundary.</param>
    /// <returns>Completion after cancellation callbacks and cursor-retirement checks.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SourceCancellationKeepsTokenAndCursorOwnership(bool beforeOpen)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task cancellationTask = Task.CompletedTask;
        using var cursor = new LatePlatformAudioTestStream(NdsAudioSourceProbeTests.BuildFixture("HWAS", 2, 2))
        {
            AfterRead = () => cancellationTask = cancellation.CancelAsync()
        };
        using var source = new WavePassThroughTestSource("canceled.hwas", () => cursor);
        if (beforeOpen)
        {
            await cancellation.CancelAsync();
        }

        var actual = Assert.Throws<OperationCanceledException>(() =>
            FormatProbeAudio.ProbeNintendoDsSource(source, cancellation.Token));
        await cancellationTask;

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(beforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(!beforeOpen, cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Unmarked original access failures retain the old unsupported I/O message and release the cursor.</summary>
    /// <param name="unauthorized">Whether the original source refuses access rather than reporting an I/O fault.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrdinarySourceFailureKeepsIoDiagnostic(bool unauthorized)
    {
        Exception failure = unauthorized
            ? new UnauthorizedAccessException("Original NDS discovery access was denied.")
            : new IOException("Original NDS discovery input failed.");
        using var cursor = new LatePlatformAudioTestStream(NdsAudioSourceProbeTests.BuildFixture("HWAS", 2, 2))
        {
            ReadFailure = failure
        };
        using var source = new WavePassThroughTestSource("unreadable.hwas", () => cursor);

        var actual = FormatProbeAudio.ProbeNintendoDsSource(source, TestContext.Current.CancellationToken);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, actual.Support);
        Assert.Equal("Nintendo DS audio", actual.FormatName);
        Assert.Equal(failure.Message, actual.UnsupportedReason);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A failed close escapes normalization, retaining completed metadata or the original read failure and retry owner.</summary>
    /// <param name="readFails">Whether an independent source fault precedes failed cursor retirement.</param>
    /// <returns>Completion after one explicit successful retirement retry.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedCursorRetirementRetainsResultOrOriginalFailure(bool readFails)
    {
        var bytes = NdsAudioSourceProbeTests.BuildFixture("HWAS", 2, 2);
        var readFailure = new IOException("Original NDS discovery read failed.");
        var closeFailure = new IOException("NDS discovery cursor is still held.");
        using var cursor = new AudioRetirementTestStream(bytes)
        {
            ReadFailure = readFails ? readFailure : null,
            CloseFailure = closeFailure,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("held.hwas", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
            FormatProbeAudio.ProbeNintendoDsSource(source, TestContext.Current.CancellationToken));

        Assert.Same(readFails ? readFailure : closeFailure, actual);
        if (readFails)
        {
            Assert.False(actual.Data.Contains("AudioSourceInput.OperationResult"));
        }
        else
        {
            var metadata = Assert.IsType<NdsAudioProbeResult>(actual.Data["AudioSourceInput.OperationResult"]);
            Assert.Equal(new NdsAudioProbeResult(22019, 2, 513d / 22019, "HWAS"), metadata);
        }
        Assert.False(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        Assert.Same(retirement, AudioSourceInput.GetRetirement(actual));

        await retirement.DisposeAsync();

        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Checks the independent, unchanged diagnostic shared by malformed and foreign NDS input.</summary>
    /// <param name="actual">The support result returned by the actual discovery facade.</param>
    private static void AssertUnsupportedNds(FormatProbe.FormatProbeResult actual)
    {
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, actual.Support);
        Assert.Equal("Nintendo DS audio", actual.FormatName);
        Assert.Equal("Not a Nitro SWAV/STRM wave or Neversoft HWAS stream", actual.UnsupportedReason);
    }
}
