using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks source-backed XA metadata and selected-channel preview against the existing byte APIs.</summary>
public sealed class XaSourcePreviewTests
{
    /// <summary>Metadata preserves the complete legacy interpretation while reading only bounded seekable headers.</summary>
    /// <param name="kind">The mono, stereo, interleaved or raw fixture.</param>
    [Theory]
    [InlineData("mono")]
    [InlineData("stereo")]
    [InlineData("multichannel")]
    [InlineData("raw")]
    public void SeekableMetadataPreservesLegacyFormatsAndRemainingRange(string kind)
    {
        var data = CreateInput(kind);
        using var cursor = new StrObservedStream(Prefix(data))
        {
            Position = 17, MaximumRead = 3, HeadersOnly = true
        };
        using var source = new WavePassThroughTestSource("metadata.xa", () => cursor);

        var metadata = XaExtractor.ProbeSource(source, TestContext.Current.CancellationToken);

        AssertMetadata(data, metadata);
        Assert.InRange(cursor.MaximumRequest, 0, 8);
        Assert.True(cursor.WasDisposed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        if (kind == "multichannel")
        {
            Assert.Equal([2, 5, 7], metadata.Channels.Select(channel => channel.ChannelNumber));
            Assert.Equal([37800, 18900, 37800], metadata.Channels.Select(channel => channel.SampleRate));
            Assert.Equal([false, true, true], metadata.Channels.Select(channel => channel.IsStereo));
            Assert.Equal([2, 2, 5], metadata.Channels.Select(channel => channel.SectorCount));
            // Channel 7: four mono sectors of a sector's samples each and one stereo sector of half as many frames.
            Assert.Equal(4.5 * XaStreamConversionFixture.SamplesPerSector / 37800, metadata.DurationSeconds);
        }
        else if (kind == "raw")
        {
            Assert.Empty(metadata.Channels);
            Assert.Equal(3.0 * 112 / 37800, metadata.DurationSeconds);
        }
        else
        {
            var channel = Assert.Single(metadata.Channels);
            Assert.Equal(kind == "stereo" ? 18900 : 37800, channel.SampleRate);
            Assert.Equal(kind == "stereo", channel.IsStereo);
        }
    }

    /// <summary>Forward-only metadata capture retains exact interpretation, bounded requests and source ownership.</summary>
    /// <param name="kind">The interleaved or raw input captured before metadata parsing.</param>
    [Theory]
    [InlineData("multichannel")]
    [InlineData("raw")]
    public void ForwardOnlyMetadataMatchesLegacyWithBoundedCapture(string kind)
    {
        var data = CreateInput(kind);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(data, writable: false),
            maximumRead: 7, exposeLength: false);
        using var source = new WavePassThroughTestSource("forward.xa", () => cursor);

        var metadata = XaExtractor.ProbeSource(source, TestContext.Current.CancellationToken);

        AssertMetadata(data, metadata);
        Assert.Equal(data.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A malformed repeated header on a later non-audio sector invalidates children and preserves raw duration fallback.</summary>
    /// <param name="sectors">Four sectors are raw-group-aligned; two sectors have no valid fallback duration.</param>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void MalformedNonAudioHeaderPreservesWholeInputFallback(int sectors)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Join(Enumerable.Range(0, sectors)
            .Select(_ => XaStreamConversionFixture.Audio(2, 0, 0x21)).ToArray());
        var offset = (sectors - 1) * XaStreamConversionFixture.SectorBytes;
        data[offset + 2] &= 0xfb;
        data[offset + 6] = data[offset + 2];
        data[offset + 4] ^= 1;
        using var source = new WavePassThroughTestSource("malformed.xa", () => new StrObservedStream(data)
        {
            HeadersOnly = true, MaximumRead = 3
        });

        var metadata = XaExtractor.ProbeSource(source, TestContext.Current.CancellationToken);
        var child = XaExtractor.ExtractChannelToWav(source, "child", 2, fixture.Actual,
            TestContext.Current.CancellationToken);

        AssertMetadata(data, metadata);
        Assert.Empty(metadata.Channels);
        if (sectors == 4)
        {
            Assert.Equal(data.Length / 128.0 * 112 / 37800, metadata.DurationSeconds);
        }
        else
        {
            Assert.Null(metadata.DurationSeconds);
        }
        Assert.Null(child);
        Assert.Empty(XaStreamConversionFixture.Files(fixture.Actual));
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Only the selected child is installed, with the exact previous PCM and its original first-sector coding.</summary>
    /// <param name="channel">A mono, low-rate stereo or full-rate stereo channel.</param>
    /// <param name="forwardOnly">Whether the input requires bounded forward-only capture.</param>
    [Theory]
    [InlineData(2, false)]
    [InlineData(5, false)]
    [InlineData(7, true)]
    public void SelectedChannelMatchesCompleteLegacyWave(int channel, bool forwardOnly)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = CreateInput("multichannel");
        var expected = XaExtractor.ExtractChannelToWav(data, "planned", channel, fixture.Expected);
        Assert.NotNull(expected);
        using var seekable = new StrObservedStream(Prefix(data)) { Position = 17, MaximumRead = 7 };
        using var forward = new WavePassThroughTestStream(new MemoryStream(data, writable: false),
            maximumRead: 7, exposeLength: false);
        using var source = new WavePassThroughTestSource("original.xa", () => forwardOnly ? forward : seekable);

        var actual = XaExtractor.ExtractChannelToWav(source, "planned", channel, fixture.Actual,
            TestContext.Current.CancellationToken);

        Assert.NotNull(actual);
        Assert.Equal(Path.Combine(fixture.Actual, $"planned_ch{channel:D2}.wav"), actual);
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        Assert.Equal([Path.GetFileName(actual)], XaStreamConversionFixture.Files(fixture.Actual));
        if (forwardOnly)
        {
            Assert.Equal(data.Length, forward.BytesRead);
            Assert.InRange(forward.MaximumRequested, 1, 64 * 1024);
            Assert.True(forward.Closed);
        }
        else
        {
            Assert.InRange(seekable.MaximumRequest, 1, XaStreamConversionFixture.SectorBytes);
            Assert.True(seekable.WasDisposed);
        }
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Out-of-range, non-audio-only and raw selections retain the old null result without creating output.</summary>
    /// <param name="kind">The sectored or raw input.</param>
    /// <param name="channel">An invalid or unavailable audio identity.</param>
    [Theory]
    [InlineData("multichannel", -1)]
    [InlineData("multichannel", 256)]
    [InlineData("multichannel", 30)]
    [InlineData("raw", 2)]
    public void MissingOrInvalidChannelReturnsNullWithoutOutput(string kind, int channel)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = CreateInput(kind);
        Assert.Null(XaExtractor.ExtractChannelToWav(data, "child", channel, fixture.Expected));
        using var source = new WavePassThroughTestSource("original.xa", () => new StrObservedStream(data)
        {
            HeadersOnly = true
        });

        var actual = XaExtractor.ExtractChannelToWav(source, "child", channel, fixture.Actual,
            TestContext.Current.CancellationToken);

        Assert.Null(actual);
        Assert.Empty(XaStreamConversionFixture.Files(fixture.Actual));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation and original read errors propagate during metadata or selected payload reads without replacing output.</summary>
    /// <param name="selectedChannel">Whether to interrupt selected PCM decoding or metadata header traversal.</param>
    /// <param name="cancel">Whether the read triggers caller cancellation or an exact source exception.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void InterruptedReadPreservesOriginalFailureAndExistingOutput(bool selectedChannel, bool cancel)
    {
        using var fixture = new XaStreamConversionFixture();
        var destination = Path.Combine(fixture.Actual, "child_ch02.wav");
        byte[] sentinel = [9, 7, 5];
        File.WriteAllBytes(destination, sentinel);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new StrObservedStream(CreateInput("multichannel")) { MaximumRead = 3 };
        var expectedFailure = new IOException("Original XA preview read failed.");
        long bytesAtInterruption = -1;
        cursor.AfterRead = () =>
        {
            if (selectedChannel && cursor.Position % XaStreamConversionFixture.SectorBytes <= 8)
            {
                return;
            }
            bytesAtInterruption = cursor.BytesRead;
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                throw expectedFailure;
            }
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);

        if (cancel)
        {
            var failure = Assert.Throws<OperationCanceledException>(() =>
                Invoke(source, selectedChannel, fixture.Actual, cancellation.Token));
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        }
        else
        {
            Assert.Same(expectedFailure, Assert.Throws<IOException>(() =>
                Invoke(source, selectedChannel, fixture.Actual, cancellation.Token)));
        }

        Assert.True(bytesAtInterruption > 0);
        Assert.Equal(bytesAtInterruption, cursor.BytesRead);
        Assert.Equal(sentinel, File.ReadAllBytes(destination));
        Assert.Equal(["child_ch02.wav"], XaStreamConversionFixture.Files(fixture.Actual));
        Assert.True(cursor.WasDisposed);
        Assert.False(source.Disposed);
    }

    /// <summary>Failed input retirement retains completed metadata or the installed child path until the same owner drains.</summary>
    /// <param name="selectedChannel">Whether the completed operation has installed a selected WAV.</param>
    /// <returns>Completion after explicit retirement of the original cursor.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloseFailureRetainsCompletedMetadataOrChild(bool selectedChannel)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = CreateInput("multichannel");
        var expected = XaExtractor.ExtractChannelToWav(data, "child", 2, fixture.Expected);
        Assert.NotNull(expected);
        var closeFailure = new IOException("XA preview cursor remains held.");
        using var cursor = new AudioRetirementTestStream(data)
        {
            CloseFailure = closeFailure, CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("original.xa", () => cursor);

        var failure = Assert.Throws<IOException>(() =>
            Invoke(source, selectedChannel, fixture.Actual, TestContext.Current.CancellationToken));

        Assert.Same(closeFailure, failure);
        Assert.Same(cursor, failure.Data["AudioSourceInput.InputRetirement"]);
        if (selectedChannel)
        {
            var actual = Assert.IsType<string>(failure.Data["AudioSourceInput.OperationResult"]);
            Assert.Equal(Path.Combine(fixture.Actual, "child_ch02.wav"), actual);
            Assert.Equal(await File.ReadAllBytesAsync(expected, TestContext.Current.CancellationToken),
                await File.ReadAllBytesAsync(actual, TestContext.Current.CancellationToken));
            Assert.Equal(["child_ch02.wav"], XaStreamConversionFixture.Files(fixture.Actual));
        }
        else
        {
            AssertMetadata(data, Assert.IsType<XaSourceMetadata>(failure.Data["AudioSourceInput.OperationResult"]));
            Assert.Empty(XaStreamConversionFixture.Files(fixture.Actual));
        }
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(failure);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.False(source.Disposed);
    }

    /// <summary>Uses three extra sectors to make the final sorted channel the unique longest independent timeline.</summary>
    /// <param name="kind">The existing compatibility fixture to extend only when interleaved.</param>
    /// <returns>A small deterministic input keeping the fixture's mono and stereo sectors.</returns>
    private static byte[] CreateInput(string kind) => kind == "multichannel"
        ? XaStreamConversionFixture.Join(XaStreamConversionFixture.Create(kind),
            XaStreamConversionFixture.Audio(7, 0, 0), XaStreamConversionFixture.Audio(7, 0, 0),
            XaStreamConversionFixture.Audio(7, 0, 0))
        : XaStreamConversionFixture.Create(kind);

    /// <summary>Places invalid leading bytes before the source cursor's admitted remaining range.</summary>
    /// <param name="data">The complete legacy payload.</param>
    /// <returns>Input whose actual payload begins at offset seventeen.</returns>
    private static byte[] Prefix(byte[] data)
    {
        var prefixed = new byte[data.Length + 17];
        prefixed.AsSpan(0, 17).Fill(0xff);
        data.CopyTo(prefixed, 17);
        return prefixed;
    }

    /// <summary>Compares every channel field and the legacy parent duration without decoding any new expected values.</summary>
    /// <param name="data">The byte API's independent complete input.</param>
    /// <param name="metadata">The source API's completed metadata.</param>
    private static void AssertMetadata(byte[] data, XaSourceMetadata metadata)
    {
        Assert.Equal<XaExtractor.XaChannelInfo>(XaExtractor.EnumerateChannels(data), metadata.Channels);
        Assert.Equal(AudioDurationProbe.Probe("XA", data), metadata.DurationSeconds);
    }

    /// <summary>Invokes either actual source route through the same failure and retained-result assertions.</summary>
    /// <param name="source">The borrowed source exposing the observed owned cursor.</param>
    /// <param name="selectedChannel">Whether to decode the selected child.</param>
    /// <param name="directory">The fixture-owned output root.</param>
    /// <param name="cancellationToken">The exact existing request token.</param>
    /// <returns>The actual metadata or selected output path.</returns>
    private static object? Invoke(AssetSource source, bool selectedChannel, string directory,
        CancellationToken cancellationToken) => selectedChannel
        ? XaExtractor.ExtractChannelToWav(source, "child", 2, directory, cancellationToken)
        : XaExtractor.ProbeSource(source, cancellationToken);
}
