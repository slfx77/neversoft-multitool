using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks bounded archived DEE/SMO input ownership and strict WAV publication without invoking FFmpeg.</summary>
public sealed class BinkSourceConversionTests
{
    private const string CleanupKey = "StrictFfmpegAudioConverter.InputCleanupFailure";

    /// <summary>The exact positioned source remainder reaches the injected decoder after the original cursor closes.</summary>
    /// <param name="smo">Whether to exercise the authored stereo SMO profile instead of mono DEE.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PositionedSourceStagesExactBytesAndRetainsPrivateInput(bool smo)
    {
        using var output = new VideoConversionTestDirectory();
        var original = Carrier(smo);
        var wave = Wave(smo ? 48_000 : 44_100, smo ? 2 : 1);
        const int origin = 11;
        using var cursor = new BinkProbeTestStream(BinkProbeTestData.AtOrigin(original, origin), original.Length + origin)
        {
            Position = origin
        };
        using var source = new WavePassThroughTestSource(smo ? "track.smo" : "track.dee", () => cursor);
        string? input = null;
        string? stage = null;
        var calls = 0;

        // Observes exact protected bytes and writes an independently authored PCM16 output.
        bool Decode(string inputPath, string outputPath, out string error, CancellationToken token)
        {
            calls++;
            input = inputPath;
            stage = outputPath;
            Assert.True(cursor.Closed);
            Assert.False(source.Disposed);
            Assert.Equal(original, Read(inputPath, token));
            Write(outputPath, wave, token);
            Assert.True(File.Exists(inputPath));
            Assert.True(Directory.Exists(Path.GetDirectoryName(inputPath)));
            error = "";
            return true;
        }

        var result = await Convert(smo, source, output.Path, Decode, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(1, calls);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(original.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        AssertSourceBorrowed(source);
        AssertRetired(input, stage);
        Assert.Equal(wave, await File.ReadAllBytesAsync(Path.Combine(output.Path, "planned.wav"),
            TestContext.Current.CancellationToken));
        Assert.Single(Directory.GetFiles(output.Path));
    }

    /// <summary>A fragmented forward-only carrier crosses a copy-buffer boundary without requesting its entire payload.</summary>
    [Fact]
    public async Task ForwardSourceStagesBoundedFragmentedReads()
    {
        using var output = new VideoConversionTestDirectory();
        var prefix = BinkProbeTestData.SparsePrefix(16_384);
        var original = new byte[65_612];
        prefix.CopyTo(original, 0);
        using var cursor = new BinkProbeTestStream(prefix, original.Length, maximumRead: 997, seekable: false);
        using var source = new WavePassThroughTestSource("forward.dee", () => cursor);
        string? input = null;
        string? stage = null;

        // Compares the complete staged carrier against the independently constructed sparse bytes.
        bool Decode(string inputPath, string outputPath, out string error, CancellationToken token)
        {
            input = inputPath;
            stage = outputPath;
            Assert.True(cursor.Closed);
            Assert.Equal(original, Read(inputPath, token));
            Write(outputPath, Wave(44_100, 1), token);
            error = "";
            return true;
        }

        var result = await Convert(false, source, output.Path, Decode, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(original.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        AssertSourceBorrowed(source);
        AssertRetired(input, stage);
    }

    /// <summary>A foreign carrier or the other strict profile cannot invoke the decoder or replace existing output.</summary>
    /// <param name="foreign">Whether to use malformed bytes rather than the valid but wrong SMO profile.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedCarrierSkipsDecoderAndPreservesDestination(bool foreign)
    {
        using var output = new VideoConversionTestDirectory();
        var destination = await EarlierOutput(output.Path);
        var original = foreign ? new byte[] { 1, 2, 3 } : Carrier(true);
        using var cursor = new BinkProbeTestStream(original, original.Length, seekable: false);
        using var source = new WavePassThroughTestSource("rejected.dee", () => cursor);
        var calls = 0;

        // Counts an unexpected decoder admission without invoking an external process.
        bool Decode(string input, string stage, out string error, CancellationToken token)
        {
            calls++;
            error = "Unexpected decoder admission.";
            return false;
        }

        var result = await Convert(false, source, output.Path, Decode, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.True(result.Skipped);
        Assert.Equal("Not an exact THPS4 PC BIKi DEE audio carrier", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.True(cursor.Closed);
        AssertSourceBorrowed(source);
        await AssertEarlierOutput(destination);
    }

    /// <summary>Partial decoder failure and success with the wrong PCM layout both retain the previous destination.</summary>
    /// <param name="wrongLayout">Whether the decoder reports success for a mismatched authored rate and channel count.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecoderFailureOrWrongPcmPreservesDestination(bool wrongLayout)
    {
        using var output = new VideoConversionTestDirectory();
        var destination = await EarlierOutput(output.Path);
        var original = Carrier(false);
        using var cursor = new BinkProbeTestStream(original, original.Length, seekable: false);
        using var source = new WavePassThroughTestSource("partial.dee", () => cursor);
        string? input = null;
        string? stage = null;

        // Produces independently invalid output instead of a valid authored PCM layout.
        bool Decode(string inputPath, string outputPath, out string error, CancellationToken token)
        {
            input = inputPath;
            stage = outputPath;
            Write(outputPath, wrongLayout ? Wave(48_000, 2) : new byte[] { 4, 5, 6 }, token);
            error = wrongLayout ? "" : "Controlled decoder failure.";
            return wrongLayout;
        }

        var result = await Convert(false, source, output.Path, Decode, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Contains(wrongLayout ? "authored DEE audio layout" : "Controlled decoder failure.",
            result.ErrorMessage, StringComparison.Ordinal);
        AssertSourceBorrowed(source);
        AssertRetired(input, stage);
        await AssertEarlierOutput(destination);
    }

    /// <summary>Read failure identity survives cursor retirement; a repeated primary is never attached to itself.</summary>
    /// <param name="sameCleanup">Whether cursor retirement raises the same exception instance as reading.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceReadFailureRetainsIdentityAndIndependentCleanup(bool sameCleanup)
    {
        using var output = new VideoConversionTestDirectory();
        var destination = await EarlierOutput(output.Path);
        var primary = new IOException("Original compressed source read failure.");
        var cleanup = sameCleanup ? primary : new IOException("Independent compressed cursor close failure.");
        var original = Carrier(false);
        using var cursor = new BinkProbeTestStream(original, original.Length, seekable: false)
        {
            ReadFailure = primary,
            FailAfterBytes = 14,
            CloseFailure = cleanup
        };
        using var source = new WavePassThroughTestSource("read-fault.dee", () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => Convert(false, source, output.Path,
            null, TestContext.Current.CancellationToken));

        Assert.Same(primary, actual);
        if (sameCleanup)
        {
            Assert.Null(actual.Data[CleanupKey]);
        }
        else
        {
            Assert.Same(cleanup, actual.Data[CleanupKey]);
        }
        Assert.Equal(1, cursor.DisposeCount);
        AssertSourceBorrowed(source);
        await AssertEarlierOutput(destination);
    }

    /// <summary>Source-thrown cancellation retains its instance; cancellation on the final EOF read retains the caller token.</summary>
    /// <param name="cancelAtEof">Whether cancellation occurs after complete copying rather than an injected source exception.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceCancellationRetainsTokenAndNeverPublishes(bool cancelAtEof)
    {
        using var output = new VideoConversionTestDirectory();
        var destination = await EarlierOutput(output.Path);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var expected = new OperationCanceledException("Original source cancellation.", cancellation.Token);
        var original = Carrier(false);
        using var cursor = new BinkProbeTestStream(original, original.Length, seekable: false)
        {
            ReadFailure = cancelAtEof ? null : expected,
            FailAfterBytes = 14
        };
        if (cancelAtEof)
        {
            cursor.AfterRead = count =>
            {
                if (count == 0)
                {
                    cancellation.Cancel();
                }
            };
        }
        using var source = new WavePassThroughTestSource("cancel.dee", () => cursor);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Convert(false, source, output.Path, null, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        if (!cancelAtEof)
        {
            Assert.Same(expected, actual);
        }
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        AssertSourceBorrowed(source);
        await AssertEarlierOutput(destination);
    }

    /// <summary>A pre-canceled request never opens or materializes the caller's source.</summary>
    [Fact]
    public async Task PreCancellationDoesNotOpenSource()
    {
        using var output = new VideoConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        using var source = new WavePassThroughTestSource("unopened.dee", () => throw new IOException("Unexpected opening."));

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Convert(false, source, output.Path, null, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Retirement failure after copying remains the original source exception and prevents decoder admission.</summary>
    [Fact]
    public async Task SourceCloseFailureRetainsIdentityBeforeDecoder()
    {
        using var output = new VideoConversionTestDirectory();
        var destination = await EarlierOutput(output.Path);
        var expected = new IOException("Original compressed cursor close failure.");
        var original = Carrier(false);
        using var cursor = new BinkProbeTestStream(original, original.Length, seekable: false) { CloseFailure = expected };
        using var source = new WavePassThroughTestSource("close.dee", () => cursor);
        var calls = 0;

        // Detects any decoder invocation after source retirement has failed.
        bool Decode(string input, string stage, out string error, CancellationToken token)
        {
            calls++;
            error = "Unexpected decoder admission.";
            return false;
        }

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            Convert(false, source, output.Path, Decode, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(0, calls);
        Assert.Equal(1, cursor.DisposeCount);
        AssertSourceBorrowed(source);
        await AssertEarlierOutput(destination);
    }

    /// <summary>A decoder's original cancellation survives independent private-directory cleanup failure.</summary>
    [Fact]
    public async Task DecoderCancellationRetainsIdentityAndCleanupDiagnostic()
    {
        using var output = new VideoConversionTestDirectory();
        var destination = await EarlierOutput(output.Path);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var expected = new OperationCanceledException("Original decoder cancellation.", cancellation.Token);
        var original = Carrier(false);
        using var cursor = new BinkProbeTestStream(original, original.Length, seekable: false);
        using var source = new WavePassThroughTestSource("decoder-cancel.dee", () => cursor);
        string? input = null;
        string? stage = null;
        string? marker = null;
        try
        {
            // Creates one test-owned sibling and cancels after a partial output write.
            bool Decode(string inputPath, string outputPath, out string error, CancellationToken token)
            {
                input = inputPath;
                stage = outputPath;
                marker = Path.Combine(Path.GetDirectoryName(inputPath)!, "nmt-bink-cleanup-" + Guid.NewGuid().ToString("N"));
                Write(marker, new byte[] { 91, 92, 93 }, token);
                Write(outputPath, new byte[] { 4, 5, 6 }, token);
                cancellation.Cancel();
                error = "";
                throw expected;
            }

            var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Convert(false, source, output.Path, Decode, cancellation.Token));

            Assert.Same(expected, actual);
            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.IsAssignableFrom<IOException>(actual.Data[CleanupKey]);
            Assert.NotNull(input);
            Assert.NotNull(stage);
            Assert.NotNull(marker);
            Assert.False(File.Exists(input));
            Assert.False(File.Exists(stage));
            Assert.Equal(new byte[] { 91, 92, 93 }, Read(marker, TestContext.Current.CancellationToken));
            AssertSourceBorrowed(source);
            await AssertEarlierOutput(destination);
        }
        finally
        {
            RemoveMarker(input, marker);
        }
    }

    /// <summary>A destination with the exact compressed input contents is rejected before decoding.</summary>
    [Fact]
    public async Task ByteIdenticalDestinationIsProtectedBeforeDecoder()
    {
        using var output = new VideoConversionTestDirectory();
        var original = Carrier(false);
        var destination = Path.Combine(output.Path, "planned.wav");
        await File.WriteAllBytesAsync(destination, original, TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(original, original.Length, seekable: false);
        using var source = new WavePassThroughTestSource("alias.dee", () => cursor);
        var calls = 0;

        // Detects an unexpected decoder invocation after alias admission should fail.
        bool Decode(string input, string stage, out string error, CancellationToken token)
        {
            calls++;
            error = "Unexpected decoder admission.";
            return false;
        }

        var result = await Convert(false, source, output.Path, Decode, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Contains("protected source file", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.Equal(original, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output.Path)));
        AssertSourceBorrowed(source);
    }

    /// <summary>Independent input retirement failure does not revoke an already validated and published successful result.</summary>
    [Fact]
    public async Task UnexpectedSiblingPreservesCompletedResultAndPublishedWave()
    {
        using var output = new VideoConversionTestDirectory();
        await EarlierOutput(output.Path);
        var original = Carrier(false);
        var wave = Wave(44_100, 1);
        using var cursor = new BinkProbeTestStream(original, original.Length, seekable: false);
        using var source = new WavePassThroughTestSource("cleanup.dee", () => cursor);
        string? input = null;
        string? stage = null;
        string? marker = null;
        try
        {
            // Produces valid output while retaining one independent test-owned private-directory entry.
            bool Decode(string inputPath, string outputPath, out string error, CancellationToken token)
            {
                input = inputPath;
                stage = outputPath;
                marker = Path.Combine(Path.GetDirectoryName(inputPath)!, "nmt-bink-cleanup-" + Guid.NewGuid().ToString("N"));
                Write(marker, new byte[] { 94, 95, 96 }, token);
                Write(outputPath, wave, token);
                Assert.True(File.Exists(inputPath));
                error = "";
                return true;
            }

            var result = await Convert(false, source, output.Path, Decode, TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.SamplesWritten);
            Assert.NotNull(input);
            Assert.NotNull(stage);
            Assert.NotNull(marker);
            Assert.False(File.Exists(input));
            Assert.False(File.Exists(stage));
            Assert.Equal(new byte[] { 94, 95, 96 }, Read(marker, TestContext.Current.CancellationToken));
            Assert.Equal(wave, await File.ReadAllBytesAsync(Path.Combine(output.Path, "planned.wav"),
                TestContext.Current.CancellationToken));
            AssertSourceBorrowed(source);
        }
        finally
        {
            RemoveMarker(input, marker);
        }
    }

    /// <summary>Both executable entry points use streamed malformed admission instead of ReadBytes or an external decoder.</summary>
    /// <param name="asynchronous">Whether to use the task-returning operation entry point.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnpreparedOperationUsesStreamedAdmission(bool asynchronous)
    {
        using var output = new VideoConversionTestDirectory();
        using var cursor = new BinkProbeTestStream(new byte[] { 1, 2, 3 }, 3, seekable: false);
        using var source = new WavePassThroughTestSource("malformed.smo", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "SMO", output.Path, "planned");

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.Equal("Not an exact THPS4 PC BIKi SMO audio carrier", result.ErrorMessage);
        Assert.True(cursor.Closed);
        AssertSourceBorrowed(source);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Caller-prepared bytes remain authoritative over an unavailable source in both executable entry points.</summary>
    /// <param name="asynchronous">Whether to use the awaited operation rather than the synchronous compatibility bridge.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedPayloadDoesNotOpenSource(bool asynchronous)
    {
        using var output = new VideoConversionTestDirectory();
        using var source = new WavePassThroughTestSource("absent.dee", () => throw new IOException("Unexpected opening."));
        var request = new AudioConversionRequest(source, source.EntryName, "DEE", output.Path, "planned")
        {
            Payload = [1, 2, 3]
        };

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.Equal("Not an exact THPS4 PC BIKi DEE audio carrier", result.ErrorMessage);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Selects the existing strict family seam without replacing the decoder or source owner.</summary>
    /// <param name="smo">Whether to use the SMO family.</param>
    /// <param name="source">The borrowed original asset.</param>
    /// <param name="directory">The test-owned destination.</param>
    /// <param name="transcoder">The optional deterministic PCM decoder.</param>
    /// <param name="token">The original test/request cancellation token.</param>
    /// <returns>The selected family operation.</returns>
    private static Task<AudioConvertResult> Convert(bool smo, AssetSource source, string directory,
        AudioPcmTranscoder? transcoder, CancellationToken token) => smo
        ? Thps4PcSmoAudio.ConvertSourceAsync(source, "planned", directory, transcoder, token)
        : Thps4PcDeeAudio.ConvertSourceAsync(source, "planned", directory, transcoder, token);

    /// <summary>Authors each existing exact BIKi profile through the established independent fixture builder.</summary>
    /// <param name="smo">Whether to author stereo 48 kHz SMO rather than mono 44.1 kHz DEE.</param>
    /// <returns>A new complete 128-byte deterministic carrier.</returns>
    private static byte[] Carrier(bool smo) => smo
        ? BinkProbeTestData.Small(48_000, 0x7000, 145_920)
        : BinkProbeTestData.Small();

    /// <summary>Authors a complete PCM16 RIFF independently of production readers and exporters.</summary>
    /// <param name="sampleRate">The literal expected sample rate.</param>
    /// <param name="channels">The literal expected mono or stereo channel count.</param>
    /// <returns>A complete header plus eight deterministic PCM bytes.</returns>
    private static byte[] Wave(int sampleRate, int channels)
    {
        var data = new byte[52];
        "RIFF"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 44);
        "WAVEfmt "u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), checked((ushort)channels));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), checked((uint)sampleRate));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(28), checked((uint)(sampleRate * channels * 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), checked((ushort)(channels * 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(34), 16);
        "data"u8.CopyTo(data.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 8);
        new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }.CopyTo(data, 44);
        return data;
    }

    /// <summary>Uses cancellable file input inside the existing synchronous decoder seam.</summary>
    /// <param name="path">The exact protected or test-owned path.</param>
    /// <param name="token">The current uncanceled request token.</param>
    /// <returns>The bounded fixture's complete bytes.</returns>
    private static byte[] Read(string path, CancellationToken token) =>
        File.ReadAllBytesAsync(path, token).GetAwaiter().GetResult();

    /// <summary>Uses cancellable file output inside the existing synchronous decoder seam.</summary>
    /// <param name="path">The exact test-owned stage or marker.</param>
    /// <param name="bytes">The bounded independent byte oracle.</param>
    /// <param name="token">The original request token.</param>
    private static void Write(string path, byte[] bytes, CancellationToken token) =>
        File.WriteAllBytesAsync(path, bytes, token).GetAwaiter().GetResult();

    /// <summary>Creates one earlier output whose bytes every failed conversion must retain.</summary>
    /// <param name="directory">The owned flat output directory.</param>
    /// <returns>The earlier destination path.</returns>
    private static async Task<string> EarlierOutput(string directory)
    {
        var path = Path.Combine(directory, "planned.wav");
        await File.WriteAllBytesAsync(path, new byte[] { 71, 72, 73 }, TestContext.Current.CancellationToken);
        return path;
    }

    /// <summary>Checks the independent earlier-output oracle and absence of leaked transactional output siblings.</summary>
    /// <param name="path">The test-owned destination.</param>
    /// <returns>Completion after reading the bounded existing output.</returns>
    private static async Task AssertEarlierOutput(string path)
    {
        Assert.Equal(new byte[] { 71, 72, 73 }, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!)));
    }

    /// <summary>Checks that the input asset stayed borrowed while only its original cursor was used.</summary>
    /// <param name="source">The original asset fixture.</param>
    private static void AssertSourceBorrowed(WavePassThroughTestSource source)
    {
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Checks owned input/output retirement after normal completion or ordinary decoder failure.</summary>
    /// <param name="input">The private input path observed during decoding.</param>
    /// <param name="stage">The transactional output path observed during decoding.</param>
    private static void AssertRetired(string? input, string? stage)
    {
        Assert.NotNull(input);
        Assert.NotNull(stage);
        Assert.False(File.Exists(input));
        Assert.False(File.Exists(stage));
        Assert.False(Directory.Exists(Path.GetDirectoryName(input)));
    }

    /// <summary>Retires only the injected marker and its now-empty exact parent, without recursive cleanup.</summary>
    /// <param name="input">The private runtime input path observed in the same decoder callback.</param>
    /// <param name="marker">The exact independently owned test sibling, when created.</param>
    private static void RemoveMarker(string? input, string? marker)
    {
        if (marker is null)
        {
            return;
        }
        Assert.NotNull(input);
        var directory = Path.GetDirectoryName(input)!;
        Assert.Equal(directory, Path.GetDirectoryName(marker));
        Assert.StartsWith("nmt-bink-cleanup-", Path.GetFileName(marker), StringComparison.Ordinal);
        File.Delete(marker);
        Directory.Delete(directory, recursive: false);
    }
}
