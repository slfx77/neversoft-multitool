// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks Ogg source admission and retirement with synthetic decoder seams and one explicit real-codec source case.</summary>
/// <param name="paths">Existing fixture locations used only by the explicitly selected real-codec source case.</param>
public sealed class OggSourceConversionTests(TestPaths paths)
{
    private static readonly byte[] _previousOutput = [91, 82, 73, 64];

    /// <summary>Decodes one identified N-Gage Ogg occurrence through the actual source route and verifies independently recorded PCM.</summary>
    /// <returns>Completion after exact source hashes, declared audio metadata, golden PCM and owned output cleanup are checked.</returns>
    /// <remarks>Missing fixture, golden data or FFmpeg is an explicit validation gap; ordinary synthetic runs do not select this case.</remarks>
    [Fact(Explicit = true)]
    public async Task RealSourceCodecConversionMatchesIdentifiedSourceAndGoldenPcm()
    {
        const int sourceBytes = 545583;
        const string sourceSha256 = "fc6d62941ec5ecd390b0cdd8db03cd02c9e9ab3a23aca22be388a93a67149d4d";
        const string build = "Tony Hawk's Pro Skater (2003-10-1, N-Gage - Final)";
        const string relativePath = "Contents/system/apps/tonyhawk/vandals.dat";
        Assert.SkipWhen(paths.SampleBuildsDir is null || paths.GoldenFilesDir is null,
            "Ogg fixture or golden directory unavailable.");
        Assert.NotNull(paths.SampleBuildsDir);
        Assert.NotNull(paths.GoldenFilesDir);
        var source = Path.Combine(paths.SampleBuildsDir, build, relativePath);
        var goldenPath = Path.Combine(paths.GoldenFilesDir, "MobileAudio.json");
        Assert.SkipWhen(!File.Exists(source) || !File.Exists(goldenPath),
            "The identified N-Gage Ogg fixture or its PCM golden file is unavailable.");
        var token = TestContext.Current.CancellationToken;
        Assert.SkipWhen(SfdConverter.FindFfmpeg(token) is null, "FFmpeg unavailable.");
        using var golden = JsonDocument.Parse(await File.ReadAllTextAsync(goldenPath, token));
        var expected = Assert.Single(golden.RootElement.GetProperty("ogg").EnumerateArray(),
            row => row.GetProperty("name").GetString() == Path.GetFileName(relativePath));
        if (expected.TryGetProperty("sourceSha256", out var recordedSource))
        {
            Assert.Equal(sourceSha256, recordedSource.GetString());
        }

        OggVorbisContainerInfo? admitted;
        await using (var original = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            Assert.Equal(sourceBytes, original.Length);
            Assert.Equal(sourceSha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(original, token)));
            original.Position = 0;
            admitted = OggVorbisContainerReader.Read(original, 64 * 1024 * 1024, token);
        }
        Assert.NotNull(admitted);
        using var directory = new AudioConversionTestDirectory();

        var result = MobileAudioFormatSupport.ConvertOggSourceToWav(new FileSystemAssetSource(source),
            "converted", directory.Path, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        var destination = Path.Combine(directory.Path, "converted.wav");
        Assert.InRange(new FileInfo(destination).Length, 44L, 2L * 1024 * 1024);
        var wave = await File.ReadAllBytesAsync(destination, token);
        Assert.True(RiffWaveReader.TryRead(wave, out var info));
        Assert.Equal(1, info.FormatTag);
        Assert.Equal(16, info.BitsPerSample);
        Assert.Equal(admitted.SampleRate, info.SampleRate);
        Assert.Equal(admitted.Channels, info.Channels);
        Assert.Equal(expected.GetProperty("pcmBytes").GetInt32(), info.DataLength);
        Assert.Equal(expected.GetProperty("pcmSha256").GetString(),
            Convert.ToHexStringLower(SHA256.HashData(wave.AsSpan(info.DataOffset, info.DataLength))));
        await using (var original = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            Assert.Equal(sourceBytes, original.Length);
            Assert.Equal(sourceSha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(original, token)));
        }
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Seekable and forward occurrences stage identical original bytes, closing their one cursor before decoding.</summary>
    /// <param name="forwardOnly">Whether the original cursor withholds seeking and length.</param>
    /// <returns>Completion after exact PCM publication and private-path retirement.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceStagesExactCarrierAfterClosingItsSingleCursor(bool forwardOnly)
    {
        using var directory = new AudioConversionTestDirectory();
        var encoded = MobileAudioTestFixtures.Vorbis();
        var original = encoded.ToArray();
        var decoded = PcmWave();
        using var cursor = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 7,
            seekable: !forwardOnly);
        using var source = new WavePassThroughTestSource("misleading.dat", () => cursor);
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "renamed.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        string? preparedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // Substitutes decoding only; production still owns source admission, capture, publication and retirement.
        // <summary>Reads the exact protected Ogg input after source closure and supplies independent matching PCM.</summary>
        // <param name="input">The retained private encoded input.</param>
        // <param name="output">The transactional PCM stage.</param>
        // <param name="error">Empty for the controlled successful decoder.</param>
        // <param name="receivedToken">The unchanged conversion token.</param>
        // <returns>True after writing the complete independent PCM fixture.</returns>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            Assert.Equal(token, receivedToken);
            preparedInput = input;
            stagedOutput = output;
            calls++;
            Assert.True(cursor.Closed);
            Assert.False(source.Disposed);
            Assert.Equal(encoded, File.ReadAllBytes(input));
            Assert.NotEqual(destination, output);
            File.WriteAllBytes(output, decoded);
            error = string.Empty;
            return true;
        }

        var result = MobileAudioFormatSupport.ConvertOggSourceToWav(source, "renamed", directory.Path,
            Decode, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Null(result.Notice);
        Assert.Equal(1, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.Equal(encoded.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        AssertRetired(preparedInput, stagedOutput);
        Assert.Equal(original, encoded);
        Assert.Equal(decoded, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Discovery uses one original cursor and returns its six-byte discriminator separately from complete validated metadata.</summary>
    /// <param name="forwardOnly">Whether the original occurrence has no seekable geometry.</param>
    /// <param name="malformed">Whether an audio byte violates the page's stored checksum.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DiscoverySeparatesPrefixFromValidatedMetadata(bool forwardOnly, bool malformed)
    {
        var encoded = MobileAudioTestFixtures.Vorbis();
        if (malformed)
        {
            encoded[^1] ^= 1;
        }
        using var cursor = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 3,
            seekable: !forwardOnly);
        using var source = new WavePassThroughTestSource("misleading.vag", () => cursor);

        var prefix = MobileAudioFormatSupport.ReadContentProbeData(source, out var complete, out var info,
            TestContext.Current.CancellationToken);

        Assert.Equal(encoded[..6], prefix);
        Assert.Equal(6, prefix.Length);
        Assert.False(complete);
        Assert.Equal(MobileAudioFormatSupport.Probe(encoded), info);
        if (malformed)
        {
            Assert.Null(info);
        }
        else
        {
            Assert.NotNull(info);
            Assert.Equal("OGG", info.Format);
            Assert.Equal(8000, info.SampleRate);
            Assert.Equal(1, info.Channels);
            Assert.Equal(8000L, info.SampleFrames);
            Assert.Equal(encoded.Length, cursor.BytesRead);
        }
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
    }

    /// <summary>Malformed CRC, EOS and header framing cannot reach decoding or replace a prior completed output.</summary>
    /// <param name="defect">The independently selected malformed carrier condition.</param>
    /// <returns>Completion after decoder refusal, cursor retirement and unchanged output readback.</returns>
    [Theory]
    [InlineData("crc")]
    [InlineData("missing-eos")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    [InlineData("serial")]
    [InlineData("setup")]
    public async Task MalformedCarrierCannotAdmitDecoderOrPublication(string defect)
    {
        using var directory = new AudioConversionTestDirectory();
        var encoded = Malformed(defect);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), 3, exposeLength: false);
        using var source = new WavePassThroughTestSource("invalid.ogg", () => cursor);
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var calls = 0;

        // <summary>Records an unexpected decoder call without creating any output.</summary>
        // <param name="input">The unexpected private Ogg input.</param>
        // <param name="output">The unexpected PCM stage.</param>
        // <param name="error">The controlled unexpected-admission diagnostic.</param>
        // <param name="receivedToken">The request token checked before recording admission.</param>
        // <returns>False if reached; the test requires no call.</returns>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            calls++;
            error = "Malformed Ogg must not reach a decoder.";
            return false;
        }

        var result = MobileAudioFormatSupport.ConvertOggSourceToWav(source, "preserved", directory.Path,
            Decode, token);

        Assert.False(result.Success);
        Assert.Equal("Invalid or truncated OGG audio", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Cancellation before opening or during original input reads preserves the exact caller token and existing output.</summary>
    /// <param name="beforeOpen">Whether cancellation precedes source opening rather than following nine read bytes.</param>
    /// <returns>Completion after source retirement and unchanged output readback.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationCannotReachDecoder(bool beforeOpen)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(MobileAudioTestFixtures.Vorbis(), false),
            3, exposeLength: false)
        {
            AfterRead = count =>
            {
                if (count >= 9)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("canceled.ogg", () => cursor);
        var calls = 0;
        if (beforeOpen)
        {
            await cancellation.CancelAsync();
        }

        // <summary>Records any decoder admission after input cancellation.</summary>
        // <param name="input">The unexpected private encoded input.</param>
        // <param name="output">The unexpected output stage.</param>
        // <param name="error">The controlled refusal diagnostic.</param>
        // <param name="receivedToken">The unchanged conversion token.</param>
        // <returns>False only if reached without observing cancellation.</returns>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            calls++;
            receivedToken.ThrowIfCancellationRequested();
            error = "Canceled Ogg must not reach a decoder.";
            return false;
        }

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            MobileAudioFormatSupport.ConvertOggSourceToWav(source, "preserved", directory.Path, Decode,
                cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, calls);
        Assert.Equal(beforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.Equal(!beforeOpen, cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput,
            await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Original source failures escape unchanged and close their one cursor during both discovery and conversion.</summary>
    /// <param name="discovery">Whether the failure occurs through metadata inspection rather than conversion staging.</param>
    /// <param name="invalidData">Whether the original source itself throws InvalidDataException, which must not become an ordinary malformed result.</param>
    /// <returns>Completion after original exception identity and unchanged output are checked.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OriginalReadFailureRetainsIdentityAndCursorRetirement(bool discovery, bool invalidData)
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        Exception expected = invalidData
            ? new InvalidDataException("Original Ogg source declared its own invalid-data failure.")
            : new IOException("Original Ogg source read failed.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(MobileAudioTestFixtures.Vorbis(), false),
            3, exposeLength: false) { ReadFailure = expected, FailAfterBytes = 9 };
        using var source = new WavePassThroughTestSource("read-fault.ogg", () => cursor);
        var calls = 0;

        // <summary>Records unexpected decoder admission after original read failure.</summary>
        // <param name="input">The unexpected private encoded input.</param>
        // <param name="output">The unexpected output stage.</param>
        // <param name="error">The controlled refusal diagnostic.</param>
        // <param name="receivedToken">The original request token.</param>
        // <returns>False if reached; the test requires no call.</returns>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            calls++;
            error = "Failed Ogg source must not reach a decoder.";
            return false;
        }

        var actual = discovery
            ? Assert.Throws(expected.GetType(), () => MobileAudioFormatSupport.ReadContentProbeData(source,
                out _, out _, token))
            : Assert.Throws(expected.GetType(), () => MobileAudioFormatSupport.ConvertOggSourceToWav(source,
                "preserved", directory.Path, Decode, token));

        Assert.Same(expected, actual);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>A failed original close retains its exact retryable cursor and prevents decoder admission.</summary>
    /// <returns>Completion after explicitly retrying that cursor retirement without reopening the asset.</returns>
    [Fact]
    public async Task OriginalCloseFailureRetainsItsRetryableOwner()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var expected = new IOException("Original Ogg source close failed.");
        using var cursor = new AudioRetirementTestStream(MobileAudioTestFixtures.Vorbis())
        {
            CloseFailure = expected,
            CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("close-fault.ogg", () => cursor);
        var calls = 0;

        // <summary>Records decoder admission while original cursor retirement remains incomplete.</summary>
        // <param name="input">The unexpected private encoded input.</param>
        // <param name="output">The unexpected PCM stage.</param>
        // <param name="error">The controlled refusal diagnostic.</param>
        // <param name="receivedToken">The unchanged request token.</param>
        // <returns>False if reached; the test requires no call.</returns>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            calls++;
            error = "Unretired Ogg source must not reach a decoder.";
            return false;
        }

        var actual = Assert.Throws<IOException>(() => MobileAudioFormatSupport.ConvertOggSourceToWav(source,
            "preserved", directory.Path, Decode, token));

        Assert.Same(expected, actual);
        Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(cursor.Closed);
        Assert.False(source.Disposed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Ordinary decoder refusals and invalid PCM retire all private files while preserving prior output.</summary>
    /// <param name="outcome">The substituted decoder failure: refusal, original I/O, absent output or malformed PCM.</param>
    /// <returns>Completion after checking failure, exact source closure and private-path retirement.</returns>
    [Theory]
    [InlineData("refused")]
    [InlineData("io")]
    [InlineData("missing-pcm")]
    [InlineData("invalid-pcm")]
    public async Task DecoderFailuresRetirePreparedInputAndOutputStage(string outcome)
    {
        using var directory = new AudioConversionTestDirectory();
        var encoded = MobileAudioTestFixtures.Vorbis();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(encoded, false), 3, exposeLength: false);
        using var source = new WavePassThroughTestSource("decoder.ogg", () => cursor);
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        string? preparedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // <summary>Produces one controlled decoder failure after verifying original input closure and exact staged bytes.</summary>
        // <param name="input">The retained exact encoded carrier.</param>
        // <param name="output">The private transactional output stage.</param>
        // <param name="error">The controlled refusal description.</param>
        // <param name="receivedToken">The unchanged request token.</param>
        // <returns>False for refusal, otherwise true after the selected malformed or missing PCM behavior.</returns>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            Assert.Equal(token, receivedToken);
            Assert.True(cursor.Closed);
            Assert.Equal(encoded, File.ReadAllBytes(input));
            preparedInput = input;
            stagedOutput = output;
            calls++;
            error = "Controlled Ogg decoder refusal.";
            if (outcome == "io")
            {
                throw new IOException("Controlled Ogg decoder read failure.");
            }
            if (outcome != "missing-pcm")
            {
                File.WriteAllBytes(output, outcome == "invalid-pcm" ? [1, 2, 3] : PcmWave());
            }
            return outcome != "refused";
        }

        var result = MobileAudioFormatSupport.ConvertOggSourceToWav(source, "preserved", directory.Path,
            Decode, token);

        Assert.False(result.Success);
        Assert.Equal(1, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        AssertRetired(preparedInput, stagedOutput);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Cancellation inside the substituted decoder drains its synchronous call before owned files retire.</summary>
    /// <returns>Completion after exact token identity, old output and private-path retirement checks.</returns>
    [Fact]
    public async Task DecoderCancellationRetiresPreparedInputAndStage()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(MobileAudioTestFixtures.Vorbis(), false),
            3, exposeLength: false);
        using var source = new WavePassThroughTestSource("decoder-cancel.ogg", () => cursor);
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        string? preparedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // <summary>Creates a complete but unpublished PCM stage, then cancels the exact conversion token.</summary>
        // <param name="input">The retained encoded input, still present during the decoder call.</param>
        // <param name="output">The unpublished PCM stage, still present when cancellation begins.</param>
        // <param name="error">Initialized before cancellation is thrown.</param>
        // <param name="receivedToken">The original linked caller token.</param>
        // <returns>Never returns successfully because cancellation is observed after staging.</returns>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            Assert.Equal(cancellation.Token, receivedToken);
            Assert.True(cursor.Closed);
            preparedInput = input;
            stagedOutput = output;
            calls++;
            File.WriteAllBytes(output, PcmWave());
            cancellation.Cancel();
            Assert.True(File.Exists(input));
            Assert.True(File.Exists(output));
            error = string.Empty;
            receivedToken.ThrowIfCancellationRequested();
            return true;
        }

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            MobileAudioFormatSupport.ConvertOggSourceToWav(source, "preserved", directory.Path, Decode,
                cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(1, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        AssertRetired(preparedInput, stagedOutput);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>A nonnull prepared payload retains precedence over the newly streamed Ogg source route in the actual operation.</summary>
    /// <returns>Completion after the malformed prepared bytes leave the original source and output untouched.</returns>
    [Fact]
    public async Task PreparedPayloadKeepsPriorityInActualOperation()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        using var source = new WavePassThroughTestSource("prepared.ogg",
            () => throw new InvalidOperationException("Prepared bytes must prevent source opening."));
        var request = new AudioConversionRequest(source, "prepared.ogg", "OGG", directory.Path, "preserved")
        {
            Payload = [1, 2, 3]
        };

        var result = AudioConversionOperations.Execute(request, token);

        Assert.False(result.Success);
        Assert.Equal("Invalid or truncated OGG audio", result.ErrorMessage);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>An oversized sparse carrier with an invalid suffix remains a bounded ordinary refusal without encoded heap materialization.</summary>
    /// <returns>Completion after checking one source capture, decoder refusal and existing output preservation.</returns>
    /// <remarks>This combined oversized/malformed case does not isolate the cap from framing refusal; configurable cap discrimination is covered by Shared.</remarks>
    [Fact]
    public async Task OversizedMalformedSourceDoesNotReachDecoderOrPublication()
    {
        using var directory = new AudioConversionTestDirectory();
        const long length = 64L * 1024 * 1024 + 1;
        using var cursor = new BinkProbeTestStream(MobileAudioTestFixtures.Vorbis(), length,
            maximumRead: 64 * 1024, seekable: false);
        using var source = new WavePassThroughTestSource("oversized.ogg", () => cursor);
        var token = TestContext.Current.CancellationToken;
        var destination = Path.Combine(directory.Path, "preserved.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, token);
        var calls = 0;

        // <summary>Records any decoder admission for the oversized carrier.</summary>
        // <param name="input">The unexpected prepared input.</param>
        // <param name="output">The unexpected PCM stage.</param>
        // <param name="error">The controlled refusal diagnostic.</param>
        // <param name="receivedToken">The original conversion token.</param>
        // <returns>False if reached; the enclosing test requires no call.</returns>
        bool Decode(string input, string output, out string error, CancellationToken receivedToken)
        {
            receivedToken.ThrowIfCancellationRequested();
            calls++;
            error = "Oversized Ogg must not reach a decoder.";
            return false;
        }

        var result = MobileAudioFormatSupport.ConvertOggSourceToWav(source, "preserved", directory.Path,
            Decode, token);

        Assert.False(result.Success);
        Assert.Equal("Invalid or truncated OGG audio", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Malformed named Ogg remains a CLI conversion failure while an unqualified DAT remains unselected.</summary>
    /// <param name="extension">The filename suffix governing the existing fallback.</param>
    /// <param name="selected">Whether the CLI retains the named input as a candidate.</param>
    /// <param name="expectedExit">The existing failure or no-candidate exit code.</param>
    /// <returns>Completion after actual CLI routing preserves the input and previous output.</returns>
    [Theory]
    [InlineData(".dat", false, 0)]
    [InlineData(".ogg", true, 1)]
    public async Task MalformedCarrierRetainsCliFilenameFallback(string extension, bool selected, int expectedExit)
    {
        using var input = new AudioConversionTestDirectory();
        using var output = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var encoded = Malformed("crc");
        var original = Path.Combine(input.Path, "malformed" + extension);
        var destination = Path.Combine(output.Path, "malformed.wav");
        await File.WriteAllBytesAsync(original, encoded, token);
        await File.WriteAllBytesAsync(destination, _previousOutput, token);

        var candidates = AudioCommand.SelectNamedCandidatePaths([original], token);

        Assert.Equal(selected ? new[] { original } : Array.Empty<string>(), candidates);
        Assert.Equal(expectedExit, AudioCommand.Execute(input.Path, output.Path, false, 0,
            cancellationToken: token));
        Assert.Equal(encoded, await File.ReadAllBytesAsync(original, token));
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, token));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output.Path)));
    }

    /// <summary>VID1 stored under an Ogg extension retains complete compatibility bytes and its existing video/audio interpretation.</summary>
    /// <returns>Completion after content routing preserves the VID1 carrier and named CLI candidate.</returns>
    [Fact]
    public async Task OggNamedVid1RetainsCompleteCompatibilityRouting()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = TestContext.Current.CancellationToken;
        var encoded = Vid1TestBuilder.CreateMultiTrackVid1(1);
        var path = Path.Combine(directory.Path, "movie.ogg");
        await File.WriteAllBytesAsync(path, encoded, token);

        var actual = MobileAudioFormatSupport.ReadContentProbeData(path, out var complete, out var info, token);

        Assert.True(complete);
        Assert.Null(info);
        Assert.Equal(encoded, actual);
        Assert.Null(MobileAudioFormatSupport.Probe(actual));
        Assert.Single(Vid1AudioExtractor.ProbeTracks(actual));
        Assert.Equal(new[] { path }, AudioCommand.SelectNamedCandidatePaths([path], token));
        Assert.Equal(encoded, await File.ReadAllBytesAsync(path, token));
    }

    /// <summary>Checks the exact private input and output paths recorded during substituted decoding.</summary>
    /// <param name="input">The prepared encoded input that must have retired.</param>
    /// <param name="output">The transactional PCM stage that must have retired.</param>
    private static void AssertRetired(string? input, string? output)
    {
        Assert.NotNull(input);
        Assert.NotNull(output);
        Assert.False(File.Exists(input));
        Assert.False(File.Exists(output));
    }

    /// <summary>Changes a bounded original fixture without invoking the production probe to decide its expected outcome.</summary>
    /// <param name="defect">The exact malformed carrier condition.</param>
    /// <returns>The independently changed complete or truncated fixture.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The requested fixture condition is unknown.</exception>
    private static byte[] Malformed(string defect)
    {
        var bytes = MobileAudioTestFixtures.Vorbis();
        switch (defect)
        {
            case "crc": bytes[^1] ^= 1; return bytes;
            case "truncated": return bytes[..^1];
            case "trailing": return [.. bytes, 0xff];
            case "missing-eos":
                return [.. bytes.AsSpan(0, bytes.Length - 29),
                    .. MobileAudioTestFixtures.OggPage([0], 3, 0, 8000)];
            case "serial":
                var last = MobileAudioTestFixtures.OggPage([0], 3, 4, 8000);
                BinaryPrimitives.WriteUInt32LittleEndian(last.AsSpan(14), 124);
                BinaryPrimitives.WriteUInt32LittleEndian(last.AsSpan(22), MobileAudioFormatSupport.PageCrc(last));
                return [.. bytes.AsSpan(0, bytes.Length - 29), .. last];
            case "setup":
                return [.. bytes.AsSpan(0, 93), .. MobileAudioTestFixtures.OggPage("\u0007vorbis"u8.ToArray(), 2, 0, 0),
                    .. bytes.AsSpan(bytes.Length - 29)];
            default: throw new ArgumentOutOfRangeException(nameof(defect));
        }
    }

    /// <summary>Authors independent mono 8 kHz PCM16 output for the final decoder seam.</summary>
    /// <returns>A complete 52-byte RIFF with four known signed sample values.</returns>
    private static byte[] PcmWave()
    {
        var wave = new byte[52];
        "RIFF"u8.CopyTo(wave);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), 44);
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), 8000);
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(28), 16000);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(34), 16);
        "data"u8.CopyTo(wave.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(40), 8);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(44), 1234);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(46), -5678);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(48), 9012);
        BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(50), -3456);
        return wave;
    }
}
