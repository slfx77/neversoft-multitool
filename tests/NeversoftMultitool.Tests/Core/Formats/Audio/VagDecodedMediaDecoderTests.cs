using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks literal VAGp PCM, progressive metadata, replay and owning provider boundaries without native UI claims.</summary>
public sealed class VagDecodedMediaDecoderTests
{
    /// <summary>Opening reads only the header; the first requested samples use one bounded original block and literal PCM.</summary>
    [Fact]
    public async Task ProgressiveAdmissionAndLiteralPcmAvoidCompletePreparation()
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new VagConversionTestStream("vagp", 1024 * 1024, maximumReadBytes: 3) { ReadableLimit = 64 };
        await using var decoder = new VagDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        var track = Assert.Single(decoder.Description.Tracks);
        Assert.Equal("audio:vagp:0", track.Id);
        Assert.Equal(new DecodedAudioFormat(32000, 1), track.Audio);
        Assert.Equal(new DecodedMediaTrackSelection(null, track.Id), decoder.Selection);
        Assert.Equal(DecodedMediaSeekKind.Replay, decoder.Description.SeekKind);
        Assert.Null(decoder.Description.Duration);
        Assert.Equal(TimeSpan.Zero, decoder.Description.TimelineOrigin);
        Assert.Equal(48, input.BytesRead);

        var samples = new float[3];
        var first = await decoder.ReadAudioAsync(samples, token);

        Assert.Equal(new DecodedAudioReadResult(0, 3, TimeSpan.Zero), first);
        Assert.Equal(new[] { 1 / 32768f, 2 / 32768f, 1 / 32768f }, samples);
        Assert.Equal(64, input.BytesRead);
        Assert.InRange(input.MaximumRequestedBytes, 1, 48);
        Assert.Null(await decoder.ReadVideoAsync(token));
        Assert.False(input.Closed);
    }

    /// <summary>The first end-marked block remains audible while later blocks, declared partial bytes and suffixes remain ignored.</summary>
    /// <param name="endFlags">End, end-with-loop or end-with-loop-start flags interpreted by the retained converter.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task InclusiveEndIgnoresLaterBlocksPartialTailAndSuffix(int endFlags)
    {
        var token = TestContext.Current.CancellationToken;
        var data = CreateData(3, partialTail: 5, suffixBytes: 16);
        data[48 + 16 + 1] = (byte)endFlags;
        data.AsSpan(48 + 32 + 2, 14).Fill(0x77);
        using var input = new StrObservedStream(data) { MaximumRead = 3 };
        await using var decoder = new VagDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        var first = new float[29];
        var second = new float[80];

        Assert.Equal(29, (await decoder.ReadAudioAsync(first, token)).FrameCount);
        var rest = await decoder.ReadAudioAsync(second, token);

        Assert.Equal(29, rest.StartFrame);
        Assert.Equal(27, rest.FrameCount);
        Assert.Equal(TimeSpan.FromTicks(9062), rest.Timestamp);
        AssertAlternating(first, 29, 0);
        AssertAlternating(second, 27, 29);
        Assert.All(second.AsSpan(27).ToArray(), sample => Assert.Equal(0f, sample));
        var eof = await decoder.ReadAudioAsync(new float[1], token);
        Assert.Equal(new DecodedAudioReadResult(56, 0, TimeSpan.FromTicks(17500)), eof);
        Assert.Equal(80, input.BytesRead);
    }

    /// <summary>Replay reconstructs predictor state at exact sample positions and reports actual EOF rather than an invented duration.</summary>
    [Fact]
    public async Task ReplayRestoresHistoryAndClampsAtActualEnd()
    {
        var token = TestContext.Current.CancellationToken;
        var data = CreateData(3);
        for (var index = 0; index < 3; index++)
        {
            data[48 + index * 16] = 0x1C;
            data.AsSpan(48 + index * 16 + 2, 14).Fill(0x22);
        }
        data[48 + 16 + 1] = 1;
        using var input = new MemoryStream(data, writable: false);
        await using var decoder = new VagDecodedMediaDecoder(input, cancellationToken: token);
        var initial = new float[4];
        await decoder.ReadAudioAsync(initial, token);
        Assert.Equal(new[] { 2 / 32768f, 3 / 32768f, 4 / 32768f, 5 / 32768f }, initial);

        var seek = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(1), decoder.Selection), token);
        var later = new float[3];
        var read = await decoder.ReadAudioAsync(later, token);

        Assert.Equal(TimeSpan.FromMilliseconds(1), seek.Position);
        Assert.Equal(32, read.StartFrame);
        Assert.Equal(TimeSpan.FromMilliseconds(1), read.Timestamp);
        Assert.Equal(new[] { 17 / 32768f, 17 / 32768f, 17 / 32768f }, later);
        var end = await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.FromSeconds(1), decoder.Selection), token);
        Assert.Equal(TimeSpan.FromTicks(17500), end.Position);
        Assert.Equal(0, (await decoder.ReadAudioAsync(later, token)).FrameCount);
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        await decoder.ReadAudioAsync(later, token);
        Assert.Equal(new[] { 2 / 32768f, 3 / 32768f, 4 / 32768f }, later);
    }

    /// <summary>Unsupported selection changes cannot consume or silently retarget the original mono track.</summary>
    /// <param name="deselect">Whether the request deselects audio instead of selecting another identity.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedSelectionLeavesNextSampleUnchanged(bool deselect)
    {
        var token = TestContext.Current.CancellationToken;
        using var input = new MemoryStream(CreateData(1), writable: false);
        await using var decoder = new VagDecodedMediaDecoder(input, cancellationToken: token);
        var sample = new float[1];
        await decoder.ReadAudioAsync(sample, token);
        var original = decoder.Selection;
        var requested = new DecodedMediaTrackSelection(null, deselect ? null : "audio:other");

        await Assert.ThrowsAsync<NotSupportedException>(() => decoder.SeekAsync(
            new DecodedMediaSeekRequest(TimeSpan.Zero, requested), token).AsTask());

        Assert.Equal(original, decoder.Selection);
        Assert.Equal(1, (await decoder.ReadAudioAsync(sample, token)).StartFrame);
        Assert.Equal(2 / 32768f, sample[0]);
    }

    /// <summary>Cancellation during a short encoded read preserves the exact token and prevents further reads until successful replay.</summary>
    [Fact]
    public async Task CanceledReadRequiresSuccessfulSeekWithoutLosingToken()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var input = new StrObservedStream(CreateData(2)) { MaximumRead = 3 };
        await using var decoder = new VagDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        input.AfterRead = cancellation.Cancel;
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await decoder.ReadAudioAsync(new float[1], cancellation.Token);
        });
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(64, input.BytesRead);
        input.AfterRead = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => decoder.ReadVideoAsync(token).AsTask());

        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        var sample = new float[1];
        Assert.Equal(0, (await decoder.ReadAudioAsync(sample, token)).StartFrame);
        Assert.Equal(1 / 32768f, sample[0]);
        Assert.False(input.WasDisposed);
    }

    /// <summary>Canceled predictor replay leaves no readable partial position and a later successful replay restores the original samples.</summary>
    [Fact]
    public async Task CanceledReplayRequiresAnotherSuccessfulSeek()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var input = new StrObservedStream(CreateData(3)) { MaximumRead = 5 };
        await using var decoder = new VagDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);
        await decoder.ReadAudioAsync(new float[3], token);
        input.AfterRead = cancellation.Cancel;

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await decoder.SeekAsync(
                new DecodedMediaSeekRequest(TimeSpan.FromMilliseconds(1), decoder.Selection), cancellation.Token);
        });

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        input.AfterRead = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => decoder.ReadAudioAsync(new float[1], token).AsTask());
        await decoder.SeekAsync(new DecodedMediaSeekRequest(TimeSpan.Zero, decoder.Selection), token);
        var sample = new float[1];
        await decoder.ReadAudioAsync(sample, token);
        Assert.Equal(1 / 32768f, sample[0]);
    }

    /// <summary>Original encoded read failures retain their exact exception identity instead of becoming codec declines.</summary>
    /// <param name="invalidData">Whether the source throws InvalidDataException rather than IOException.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceReadFailureIdentityAndFaultBoundaryArePreserved(bool invalidData)
    {
        var token = TestContext.Current.CancellationToken;
        Exception expected = invalidData ? new InvalidDataException("Original VAGp input fault.") : new IOException("Original VAGp input fault.");
        var data = CreateData(1);
        using var input = new BinkProbeTestStream(data, data.Length, maximumRead: 3)
        {
            ReadFailure = expected, FailAfterBytes = 48
        };
        await using var decoder = new VagDecodedMediaDecoder(input, leaveOpen: true, cancellationToken: token);

        var actual = await Record.ExceptionAsync(async () =>
        {
            await decoder.ReadAudioAsync(new float[1], token);
        });

        Assert.Same(expected, actual);
        Assert.False(input.Closed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => decoder.ReadAudioAsync(new float[1], token).AsTask());
    }

    /// <summary>Normal retirement closes an owned cursor while explicitly borrowed cursors remain available.</summary>
    /// <param name="leaveOpen">Whether the decoder borrows the input instead of taking ownership.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalHonorsOriginalCursorOwnership(bool leaveOpen)
    {
        using var input = new AudioRetirementTestStream(CreateData(1));
        await using var decoder = new VagDecodedMediaDecoder(input, leaveOpen, TestContext.Current.CancellationToken);

        await decoder.DisposeAsync();

        Assert.Equal(!leaveOpen, input.Closed);
        Assert.Equal(leaveOpen ? 0 : 1, input.DisposeAttempts);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => decoder.ReadAudioAsync(
            new float[1], TestContext.Current.CancellationToken).AsTask());
    }

    /// <summary>Unsupported construction with a failed close retains the unpublished decoder for ordered retry.</summary>
    [Fact]
    public async Task RejectedConstructionRetainsFailedInputOwner()
    {
        var closeFailure = new IOException("VAGp rejected cursor remains held.");
        using var input = new AudioRetirementTestStream(new byte[16])
        {
            CloseFailure = closeFailure, CloseFailuresRemaining = 1
        };

        var failure = Assert.Throws<NotSupportedException>(() => new VagDecodedMediaDecoder(
            input, cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(input.Closed);
        Assert.Same(closeFailure, failure.Data["VagDecodedMediaDecoder.CleanupFailure"]);
        var retained = Assert.IsAssignableFrom<IDecodedMediaDecoder>(failure.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        await retained.DisposeAsync();
        Assert.True(input.Closed);
        Assert.Equal(2, input.DisposeAttempts);
    }

    /// <summary>A successful decoder retains the same failing input owner until an explicit disposal retry succeeds.</summary>
    [Fact]
    public async Task NormalDisposalFailureCanRetryWithoutReopening()
    {
        var token = TestContext.Current.CancellationToken;
        var expected = new IOException("VAGp active cursor remains held.");
        using var input = new AudioRetirementTestStream(CreateData(1))
        {
            CloseFailure = expected, CloseFailuresRemaining = 1
        };
        await using var decoder = new VagDecodedMediaDecoder(input, cancellationToken: token);

        var actual = await Record.ExceptionAsync(async () =>
        {
            await decoder.DisposeAsync();
        });

        Assert.Same(expected, actual);
        Assert.False(input.Closed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => decoder.ReadVideoAsync(token).AsTask());
        await decoder.DisposeAsync();
        Assert.True(input.Closed);
        Assert.Equal(2, input.DisposeAttempts);
    }

    /// <summary>Unsupported new profiles still have their existing byte-based WAV conversion, preserving the legacy fallback distinction.</summary>
    /// <param name="kind">Raw SPU, KVAG or a header that the unchanged parser treats as raw input.</param>
    [Theory]
    [InlineData("raw")]
    [InlineData("kvag")]
    [InlineData("bad-rate")]
    public void UnsupportedLayoutsRetainExistingWavConversion(string kind)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = UnsupportedData(kind);
        using var input = new MemoryStream(data, writable: false);
        Assert.Throws<NotSupportedException>(() => new VagDecodedMediaDecoder(
            input, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(input.CanRead);

        var original = VagDecoder.ConvertToWav(data, "legacy", directory.Path);

        Assert.True(original.Success, original.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(directory.Path, "legacy.wav")));
    }

    /// <summary>The conservative original PCM-array cap declines a sparse extent using only its header, leaving early-end fallback to conversion.</summary>
    [Fact]
    public void ConservativePcmBoundDeclinesWithoutReadingPayload()
    {
        var encodedBytes = ((long)Array.MaxLength / (28 * 2) + 1) * 16;
        using var input = new VagConversionTestStream("vagp", encodedBytes) { ReadableLimit = 48 };

        Assert.Throws<NotSupportedException>(() => new VagDecodedMediaDecoder(
            input, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(48, input.BytesRead);
        Assert.False(input.Closed);
    }

    /// <summary>A parsed header with incomplete declared data reports corruption rather than returning unsupported.</summary>
    [Fact]
    public void RecognizedTruncationRetainsSpecificFailure()
    {
        var data = CreateData(1);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), 32);
        using var input = new AudioRetirementTestStream(data);

        var failure = Assert.Throws<InvalidDataException>(() => new VagDecodedMediaDecoder(
            input, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("VAG payload is truncated: header declares 32 bytes, but only 16 bytes are available.", failure.Message);
        Assert.True(input.Closed);
    }

    /// <summary>The provider recognizes actual VAGp bytes under unrelated suffixes and closes its own handle without deleting prepared input.</summary>
    [Fact]
    public async Task ProviderUsesContentAndKeepsPreparedFileCallerOwned()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.bin");
        var data = CreateData(1);
        await File.WriteAllBytesAsync(path, data, token);
        var provider = new VagMediaDecoderProvider();
        Assert.Equal("neversoft-vagp", provider.Id);
        await using var decoder = await provider.TryOpenAsync(new MediaDecoderInput(path, "original.not-a-vag"), token);
        Assert.NotNull(decoder);
        var samples = new float[2];
        Assert.Equal(2, (await decoder.ReadAudioAsync(samples, token)).FrameCount);
        Assert.Equal(new[] { 1 / 32768f, 2 / 32768f }, samples);

        await decoder.DisposeAsync();

        Assert.Equal(data, await File.ReadAllBytesAsync(path, token));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(data.Length, exclusive.Length);
    }

    /// <summary>Provider null results mean fully retired unsupported bytes; recognized corruption and missing inputs remain failures.</summary>
    /// <param name="kind">An unsupported raw input, recognized truncation or missing file.</param>
    [Theory]
    [InlineData("raw")]
    [InlineData("truncated")]
    [InlineData("missing")]
    public async Task ProviderSeparatesUnsupportedCorruptAndMissingInputs(string kind)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.vag");
        var data = kind == "raw" ? UnsupportedData("raw") : CreateData(1);
        if (kind == "truncated")
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), 32);
        }
        if (kind != "missing")
        {
            await File.WriteAllBytesAsync(path, data, token);
        }
        var input = new MediaDecoderInput(path, "source.vag");
        var provider = new VagMediaDecoderProvider();
        if (kind == "raw")
        {
            Assert.Null(await provider.TryOpenAsync(input, token));
        }
        else if (kind == "truncated")
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
            {
                await provider.TryOpenAsync(input, token);
            });
        }
        else
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => provider.TryOpenAsync(input, token).AsTask());
        }
        if (kind != "missing")
        {
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Equal(data.Length, exclusive.Length);
        }
    }

    /// <summary>A canceled provider request preserves the exact token before attempting to open a nonexistent prepared file.</summary>
    [Fact]
    public async Task ProviderPreCancellationPrecedesMissingInputOpen()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "missing.vag");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new VagMediaDecoderProvider()
            .TryOpenAsync(new MediaDecoderInput(path, "source.vag"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(File.Exists(path));
    }

    /// <summary>Shared measures the actual end of an independent unknown-duration Replay decoder without advancing another playback cursor.</summary>
    [Fact]
    public async Task IndependentTimelineAndAnalysisIdentityPreservePlaybackCursor()
    {
        var token = TestContext.Current.CancellationToken;
        var data = CreateData(3);
        data[48 + 16 + 1] = 1;
        using var playbackInput = new StrObservedStream(data);
        await using var playback = new VagDecodedMediaDecoder(playbackInput, leaveOpen: true, cancellationToken: token);
        var before = playbackInput.BytesRead;
        var firstIdentity = await playback.GetAnalysisIdentityAsync(token);
        Assert.Equal(before, playbackInput.BytesRead);
        using var independentInput = new MemoryStream(data, writable: false);
        await using var independent = new DecodedMediaSession(new VagDecodedMediaDecoder(independentInput, cancellationToken: token));

        var timeline = await DecodedMediaTimelineScanner.ReadAsync(independent, playback.Description, token);

        Assert.Null(playback.Description.Duration);
        Assert.Equal(TimeSpan.FromTicks(17500), timeline.Duration);
        Assert.True(Assert.Single(timeline.Extents).IsComplete);
        Assert.Equal(before, playbackInput.BytesRead);
        var sample = new float[1];
        Assert.Equal(0, (await playback.ReadAudioAsync(sample, token)).StartFrame);
        Assert.Equal(1 / 32768f, sample[0]);
        Assert.Equal(firstIdentity, await playback.GetAnalysisIdentityAsync(token));
    }

    /// <summary>A source read error stays primary when constructor cleanup also fails, with the same owner retained for retry.</summary>
    [Fact]
    public async Task ConstructorReadAndCloseFailuresRetainOriginalIdentities()
    {
        var expected = new IOException("VAGp original header read failed.");
        var cleanup = new IOException("VAGp original header cursor close failed.");
        using var input = new AudioRetirementTestStream(CreateData(1))
        {
            ReadFailure = expected, CloseFailure = cleanup, CloseFailuresRemaining = 1
        };

        var actual = Assert.Throws<IOException>(() => new VagDecodedMediaDecoder(
            input, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Same(cleanup, actual.Data["VagDecodedMediaDecoder.CleanupFailure"]);
        Assert.False(input.Closed);
        var retained = Assert.IsAssignableFrom<IDecodedMediaDecoder>(actual.Data[IMediaDecoderProvider.PartialDecoderDataKey]);
        await retained.DisposeAsync();
        Assert.True(input.Closed);
    }

    /// <summary>Builds tiny VAGp bytes with shift-twelve low-first nibbles encoding the literal repeating PCM values one and two.</summary>
    /// <param name="blocks">The complete encoded block count.</param>
    /// <param name="partialTail">Ignored bytes inside the declared payload after its complete blocks.</param>
    /// <param name="suffixBytes">Ignored bytes outside the header's declared payload.</param>
    /// <returns>The exact small encoded carrier, without invoking a production encoder or decoder.</returns>
    private static byte[] CreateData(int blocks, int partialTail = 0, int suffixBytes = 0)
    {
        var payload = checked(blocks * 16 + partialTail);
        var data = new byte[checked(48 + payload + suffixBytes)];
        "VAGp"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), 0x20);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), payload);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), 32000);
        for (var block = 0; block < blocks; block++)
        {
            data[48 + block * 16] = 0x0C;
            data.AsSpan(48 + block * 16 + 2, 14).Fill(0x21);
        }
        return data;
    }

    /// <summary>Checks independently specified alternating signed-short PCM across arbitrary read boundaries.</summary>
    /// <param name="actual">The caller-owned normalized PCM buffer.</param>
    /// <param name="count">The actually written prefix length.</param>
    /// <param name="start">Its original absolute frame index.</param>
    private static void AssertAlternating(float[] actual, int count, int start)
    {
        for (var index = 0; index < count; index++)
        {
            Assert.Equal(((start + index) % 2 + 1) / 32768f, actual[index]);
        }
    }

    /// <summary>Creates small raw, KVAG or parser-rejected carriers whose existing WAV conversion remains valid.</summary>
    /// <param name="kind">The precise original fallback representation.</param>
    /// <returns>The complete literal-header and two-nibble encoded input.</returns>
    private static byte[] UnsupportedData(string kind)
    {
        var data = CreateData(2);
        if (kind == "bad-rate")
        {
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16), 0);
            return data;
        }
        if (kind == "raw")
        {
            return data.AsSpan(48).ToArray();
        }
        var kvag = new byte[14 + 16];
        "KVAG"u8.CopyTo(kvag);
        BinaryPrimitives.WriteUInt32LittleEndian(kvag.AsSpan(4), 16);
        BinaryPrimitives.WriteInt32LittleEndian(kvag.AsSpan(8), 22050);
        kvag.AsSpan(14).Fill(0x21);
        return kvag;
    }
}
