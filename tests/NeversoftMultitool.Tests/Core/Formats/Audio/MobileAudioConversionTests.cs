using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks the actual mobile converter's admitted ranges, transactional PCM publication and owned retirement.</summary>
/// <param name="paths">Existing fixture locations used only by the two explicitly selected real-codec cases.</param>
public sealed class MobileAudioConversionTests(TestPaths paths)
{
    /// <summary>Independent PCM values supplied only by the substituted final decoder.</summary>
    private static readonly short[] _decodedSamples = [1234, -5678, 9012, -3456];

    /// <summary>An existing destination sentinel which must survive every unsuccessful conversion.</summary>
    private static readonly byte[] _previousOutput = [91, 82, 73, 64];

    /// <summary>Two identified mobile files decode through the production codec to independently recorded PCM.</summary>
    /// <param name="format">The admitted mobile codec identity.</param>
    /// <param name="build">The exact retained build directory, without corpus enumeration.</param>
    /// <param name="relativePath">The original file path within that build.</param>
    /// <param name="sourceBytes">The independently identified encoded extent.</param>
    /// <param name="sourceSha256">The independently recorded SHA-256 identity of the original encoded bytes.</param>
    /// <remarks>Missing private fixtures or FFmpeg are explicit gaps; default synthetic runs do not select these cases.</remarks>
    [Theory(Explicit = true)]
    [InlineData("OGG", "Tony Hawk's Pro Skater (2003-10-1, N-Gage - Final)",
        "Contents/system/apps/tonyhawk/vandals.dat", 545583,
        "fc6d62941ec5ecd390b0cdd8db03cd02c9e9ab3a23aca22be388a93a67149d4d")]
    [InlineData("AMR", "Tony Hawk's Downhill Jam (2009-2-3, J2ME - Final; 1.0.2)",
        "Contents/data/sound/boost_0795.amr", 783,
        "6a62cb699272ac25a3aca76d1822801d49ac9c3fee49324265d7d28e09656ca2")]
    public async Task RealCodecConversionMatchesIdentifiedSourceAndGoldenPcm(
        string format, string build, string relativePath, int sourceBytes, string sourceSha256)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null || paths.GoldenFilesDir is null,
            "Mobile fixture or golden directory unavailable.");
        Assert.NotNull(paths.SampleBuildsDir);
        Assert.NotNull(paths.GoldenFilesDir);
        var source = Path.Combine(paths.SampleBuildsDir, build, relativePath);
        var goldenPath = Path.Combine(paths.GoldenFilesDir, "MobileAudio.json");
        Assert.SkipWhen(!File.Exists(source) || !File.Exists(goldenPath),
            "The identified mobile fixture or its PCM golden file is unavailable.");
        var token = TestContext.Current.CancellationToken;
        Assert.SkipWhen(SfdConverter.FindFfmpeg(token) is null, "FFmpeg unavailable.");
        using var golden = JsonDocument.Parse(await File.ReadAllTextAsync(goldenPath, token));
        var expected = Assert.Single(golden.RootElement.GetProperty(format.ToLowerInvariant()).EnumerateArray(),
            row => row.GetProperty("name").GetString() == Path.GetFileName(relativePath));
        if (expected.TryGetProperty("sourceSha256", out var recordedSource))
        {
            Assert.Equal(sourceSha256, recordedSource.GetString());
        }

        Assert.Equal(sourceBytes, new FileInfo(source).Length);
        var encoded = await File.ReadAllBytesAsync(source, token);
        Assert.Equal(sourceBytes, encoded.Length);
        Assert.Equal(sourceSha256, Convert.ToHexStringLower(SHA256.HashData(encoded)));
        var admitted = MobileAudioFormatSupport.Probe(encoded);
        Assert.NotNull(admitted);
        Assert.Equal(format, admitted.Format);
        using var directory = new AudioConversionTestDirectory();
        var result = Assert.IsType<AudioConvertResult>(MobileAudioFormatSupport.ConvertToWav(
            format, encoded, "converted", directory.Path, token));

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
        Assert.Equal(sourceSha256, Convert.ToHexStringLower(SHA256.HashData(encoded)));
        Assert.Equal(sourceBytes, new FileInfo(source).Length);
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Each admitted codec stages its exact authored range, then publishes only the independently supplied PCM WAV.</summary>
    /// <param name="format">The existing explicit mobile format identity.</param>
    /// <param name="recovered">Whether the MP3 carrier contains the original fragment and zero-padding recovery case.</param>
    [Theory]
    [InlineData("AMR", false)]
    [InlineData("OGG", false)]
    [InlineData("MP3", false)]
    [InlineData("MP3", true)]
    public async Task ConversionStagesExactPayloadAndPreservesNotice(string format, bool recovered)
    {
        using var directory = new AudioConversionTestDirectory();
        var encoded = Carrier(format, recovered);
        var original = encoded.ToArray();
        var expectedInput = recovered ? MobileAudioTestFixtures.RawMp3() : original;
        var rate = format == "MP3" ? 16000 : 8000;
        var channels = format == "MP3" ? 2 : 1;
        var decoded = PcmWave(rate, channels);
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        string? preparedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // Substitutes decoding only; range admission, protection, output validation and publication remain production code.
        bool Decode(string inputPath, string outputPath, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal(TestContext.Current.CancellationToken, token);
            calls++;
            preparedInput = inputPath;
            stagedOutput = outputPath;
            Assert.Equal(expectedInput, File.ReadAllBytes(inputPath));
            Assert.NotEqual(destination, outputPath);
            AssertReadProtection(inputPath);
            File.WriteAllBytes(outputPath, decoded);
            error = string.Empty;
            return true;
        }

        var result = Assert.IsType<AudioConvertResult>(MobileAudioFormatSupport.ConvertToWav(
            format, encoded, "converted", directory.Path, Decode, TestContext.Current.CancellationToken));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(recovered
            ? "Recovered complete MP3 frames; omitted 93 leading bytes and 3974 trailing zero bytes."
            : null, result.Notice);
        Assert.Equal(1, calls);
        Assert.Equal(original, encoded);
        Assert.Equal(decoded, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        AssertRetiredStages(preparedInput, stagedOutput);
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Original content admission rejects wrong format, truncated frames and corrupt Ogg checksums before decoding.</summary>
    /// <param name="format">The explicitly requested format whose original failure message must be preserved.</param>
    /// <param name="corrupt">Whether the matching carrier is malformed instead of belonging to another format.</param>
    [Theory]
    [InlineData("MP3", false)]
    [InlineData("AMR", true)]
    [InlineData("OGG", true)]
    public async Task InvalidContentPreservesOriginalErrorAndDestination(string format, bool corrupt)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        var encoded = corrupt ? Carrier(format) : MobileAudioTestFixtures.Amr();
        if (format == "AMR" && corrupt)
        {
            encoded = encoded[..^1];
        }
        else if (format == "OGG" && corrupt)
        {
            encoded[^1] ^= 0x20;
        }
        var original = encoded.ToArray();
        var calls = 0;

        // Records unexpected decoder admission without hiding it behind a successful fake output.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            error = "Unexpected mobile decoder admission.";
            return false;
        }

        var result = Assert.IsType<AudioConvertResult>(MobileAudioFormatSupport.ConvertToWav(
            format, encoded, "converted", directory.Path, Decode, TestContext.Current.CancellationToken));

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal($"Invalid or truncated {format} audio", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.Equal(original, encoded);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>An unsupported format retains the nullable unhandled result without invoking the decoder or creating output.</summary>
    [Fact]
    public void UnsupportedFormatRemainsUnhandled()
    {
        using var directory = new AudioConversionTestDirectory();
        var calls = 0;

        // An unhandled format must never reach the final decoder.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            error = "Unexpected decoder admission.";
            return false;
        }

        Assert.Null(MobileAudioFormatSupport.ConvertToWav("unknown", MobileAudioTestFixtures.Amr(),
            "converted", directory.Path, Decode, TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    /// <summary>Pre-cancellation preserves the exact token and leaves both the encoded carrier and prior destination untouched.</summary>
    [Fact]
    public async Task PreCanceledConversionDoesNotInvokeDecoder()
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        var encoded = MobileAudioTestFixtures.Amr();
        var original = encoded.ToArray();
        var token = new CancellationToken(true);
        var calls = 0;

        // Counts any admission occurring after the already-canceled entry boundary.
        bool Decode(string input, string output, out string error, CancellationToken cancellation)
        {
            calls++;
            error = "Unexpected decoder admission.";
            return false;
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() => MobileAudioFormatSupport.ConvertToWav(
            "AMR", encoded, "converted", directory.Path, Decode, token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, calls);
        Assert.Equal(original, encoded);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Decoder failures and malformed PCM preserve the original mobile diagnostics, destination and encoded source.</summary>
    /// <param name="outcome">The final decoder or output-validation failure injected after real input preparation.</param>
    [Theory]
    [InlineData("false")]
    [InlineData("io")]
    [InlineData("missing")]
    [InlineData("invalid")]
    [InlineData("wrong-rate")]
    [InlineData("wrong-channels")]
    public async Task FailedConversionRetainsPreviousOutputAndCleansStages(string outcome)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        var encoded = MobileAudioTestFixtures.Amr();
        var original = encoded.ToArray();
        string? preparedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // Supplies one failure at the final decoder boundary while retaining real staged-input and PCM validation.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            calls++;
            preparedInput = input;
            stagedOutput = output;
            Assert.Equal(original, File.ReadAllBytes(input));
            if (outcome == "io")
            {
                throw new IOException("decoder IO failure");
            }
            error = "decoder refused";
            if (outcome == "false")
            {
                return false;
            }
            if (outcome != "missing")
            {
                var rate = outcome == "wrong-rate" ? 16000 : 8000;
                var channels = outcome == "wrong-channels" ? 2 : 1;
                var wave = outcome == "invalid" ? _previousOutput
                    : PcmWave(rate, channels);
                File.WriteAllBytes(output, wave);
            }
            return true;
        }

        var result = Assert.IsType<AudioConvertResult>(MobileAudioFormatSupport.ConvertToWav(
            "AMR", encoded, "converted", directory.Path, Decode, TestContext.Current.CancellationToken));

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(outcome switch
        {
            "false" => "decoder refused",
            "io" => "decoder IO failure",
            _ => "Decoder produced no matching PCM WAV audio"
        }, result.ErrorMessage);
        Assert.Equal(1, calls);
        Assert.Equal(original, encoded);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        AssertRetiredStages(preparedInput, stagedOutput);
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>A locked Windows PCM stage preserves the primary decoder, validation or caller cancellation failure.</summary>
    /// <param name="outcome">The original failure raised before the independent stage-deletion failure.</param>
    /// <remarks>Failed stage retirement retains the prepared input. The test releases its handle and drains the ordered owner in finally.</remarks>
    [Theory]
    [InlineData("false")]
    [InlineData("invalid")]
    [InlineData("cancel")]
    public async Task StageCleanupFailurePreservesPrimaryFailureAndRetainedPath(string outcome)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows deny-delete file sharing is required.");
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        var encoded = MobileAudioTestFixtures.Amr();
        var original = encoded.ToArray();
        var callerError = new OperationCanceledException("Original mobile caller cancellation.", cancellation.Token);
        FileStream? retainedStage = null;
        string? preparedInput = null;
        string? stagedOutput = null;
        IAsyncDisposable? retirement = null;

        // Pins only the output stage after writing; the original failure must outlive the independent delete failure.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            Assert.Equal(cancellation.Token, token);
            preparedInput = input;
            stagedOutput = output;
            File.WriteAllBytes(output, outcome == "invalid" ? _previousOutput : PcmWave(8000, 1));
            retainedStage = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (outcome == "cancel")
            {
                cancellation.Cancel();
                throw callerError;
            }
            error = "decoder refused before stage cleanup";
            return outcome != "false";
        }

        try
        {
            var error = Record.Exception(() => MobileAudioFormatSupport.ConvertToWav(
                "AMR", encoded, "converted", directory.Path, Decode, cancellation.Token));
            retirement = error?.Data[Slfx77.Multitool.Media.Processes.StreamingMediaProcess.RetirementDataKey]
                as IAsyncDisposable;

            Assert.NotNull(error);
            if (outcome == "cancel")
            {
                Assert.Same(callerError, error);
                Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(error).CancellationToken);
            }
            else
            {
                Assert.IsType<InvalidDataException>(error);
                Assert.Equal(outcome == "false" ? "decoder refused before stage cleanup"
                    : "Decoder produced no matching PCM WAV audio", error.Message);
            }
            var cleanup = Assert.IsAssignableFrom<Exception>(
                error.Data[StrictFfmpegAudioConverter.PublicationCleanupDataKey]);
            Assert.NotSame(error, cleanup);
            Assert.True(cleanup is IOException or UnauthorizedAccessException);
            Assert.Equal(stagedOutput, error.Data[StrictFfmpegAudioConverter.StagedOutputPathDataKey]);
            Assert.NotNull(preparedInput);
            Assert.NotNull(stagedOutput);
            var preparedDirectory = Path.GetDirectoryName(preparedInput);
            Assert.NotNull(preparedDirectory);
            Assert.True(File.Exists(preparedInput));
            Assert.True(Directory.Exists(preparedDirectory));
            Assert.True(File.Exists(stagedOutput));
            Assert.Equal(preparedInput, error.Data["MobileAudioFormatSupport.PreparedInputPath"]);
            Assert.Equal(original, encoded);
            Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
            Assert.Equal(2, Directory.GetFiles(directory.Path).Length);
            Assert.NotNull(retirement);
            var retryFailure = await Record.ExceptionAsync(async () =>
            {
                await retirement.DisposeAsync();
            });
            Assert.True(retryFailure is IOException or UnauthorizedAccessException);
            Assert.Same(cleanup, error.Data[StrictFfmpegAudioConverter.PublicationCleanupDataKey]);
            Assert.True(File.Exists(stagedOutput));
            Assert.True(File.Exists(preparedInput));
            Assert.True(Directory.Exists(preparedDirectory));
            Assert.Equal(original, encoded);
            Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));

            Assert.NotNull(retainedStage);
            await retainedStage.DisposeAsync();
            retainedStage = null;
            await retirement.DisposeAsync();
            Assert.False(File.Exists(stagedOutput));
            Assert.False(File.Exists(preparedInput));
            Assert.False(Directory.Exists(preparedDirectory));
            Assert.Equal(original, encoded);
            Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (retainedStage is not null)
            {
                await retainedStage.DisposeAsync();
            }
            if (retirement is not null)
            {
                await retirement.DisposeAsync();
            }
            else if (stagedOutput is not null)
            {
                DeleteOwnedStage(stagedOutput, directory.Path);
            }
        }
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Canceling after staged PCM exists prevents publication irrespective of the decoder's subsequent result.</summary>
    /// <param name="outcome">Whether the decoder returns success, failure or throws an I/O error after cancellation.</param>
    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("io")]
    public async Task DecoderCancellationPreservesCallerTokenAndPriorOutput(string outcome)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        var encoded = MobileAudioTestFixtures.Amr();
        var original = encoded.ToArray();
        string? preparedInput = null;
        string? stagedOutput = null;

        // Makes cancellation observable only after a complete decoder-owned PCM stage has been written.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            Assert.Equal(cancellation.Token, token);
            preparedInput = input;
            stagedOutput = output;
            File.WriteAllBytes(output, PcmWave(8000, 1));
            cancellation.Cancel();
            if (outcome == "io")
            {
                throw new IOException("decoder failed after caller cancellation");
            }
            error = "decoder refused after caller cancellation";
            return outcome == "true";
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() => MobileAudioFormatSupport.ConvertToWav(
            "AMR", encoded, "converted", directory.Path, Decode, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(original, encoded);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        AssertRetiredStages(preparedInput, stagedOutput);
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>The mobile runner preserves original process error text while validating real prepared input and output ownership.</summary>
    /// <param name="emptyError">Whether a failed fake process returns whitespace instead of its diagnostic.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProcessFailurePreservesMobileErrorText(bool emptyError)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        var encoded = MobileAudioTestFixtures.Amr();
        string? preparedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        // Reuses the production mobile runner while substituting only executable lookup and its already-owned process task.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            preparedInput = input;
            stagedOutput = output;
            return StrictFfmpegAudioConverter.RunMobileFfmpeg(input, output, "AMR", out error,
                findFfmpeg: _ => "fake decoder executable",
                runProcess: (info, processToken) =>
                {
                    calls++;
                    processToken.ThrowIfCancellationRequested();
                    Assert.Equal(encoded, File.ReadAllBytes(input));
                    AssertMobileArguments(info, input, output);
                    return Task.FromResult(new AudioProcessResult(7, emptyError ? " \r\n " : " decoder refused \r\n"));
                }, cancellationToken: token);
        }

        var result = Assert.IsType<AudioConvertResult>(MobileAudioFormatSupport.ConvertToWav(
            "AMR", encoded, "converted", directory.Path, Decode, TestContext.Current.CancellationToken));

        Assert.False(result.Success);
        Assert.Equal(emptyError ? "ffmpeg decoding failed" : "decoder refused", result.ErrorMessage);
        Assert.Equal(1, calls);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        AssertRetiredStages(preparedInput, stagedOutput);
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Missing executable discovery preserves the original mobile error without allocating process or deadline ownership.</summary>
    [Fact]
    public async Task MissingExecutableDoesNotAdmitProcessOrDeadline()
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, TestContext.Current.CancellationToken);
        string? preparedInput = null;
        string? stagedOutput = null;
        var processCalls = 0;
        var deadlineCalls = 0;

        // Reuses real range preparation and mobile discovery policy, while proving no nonexistent decoder is admitted.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            preparedInput = input;
            stagedOutput = output;
            return StrictFfmpegAudioConverter.RunMobileFfmpeg(input, output, "AMR", out error,
                findFfmpeg: _ => null,
                runProcess: (_, _) =>
                {
                    processCalls++;
                    return Task.FromResult(new AudioProcessResult(0, string.Empty));
                }, createDeadline: () =>
                {
                    deadlineCalls++;
                    return new CancellationTokenSource();
                }, cancellationToken: token);
        }

        var result = Assert.IsType<AudioConvertResult>(MobileAudioFormatSupport.ConvertToWav(
            "AMR", MobileAudioTestFixtures.Amr(), "converted", directory.Path, Decode,
            TestContext.Current.CancellationToken));

        Assert.False(result.Success);
        Assert.Equal("ffmpeg not found on PATH", result.ErrorMessage);
        Assert.Equal(0, processCalls);
        Assert.Equal(0, deadlineCalls);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        AssertRetiredStages(preparedInput, stagedOutput);
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Controlled deadline and caller cancellation wait for process drainage before releasing mobile inputs or stages.</summary>
    /// <param name="cancelCaller">Whether the caller also cancels and therefore takes precedence over the deadline diagnostic.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDrainsProcessBeforeRetiringInputs(bool cancelCaller)
    {
        Assert.Equal(120000, StrictFfmpegAudioConverter.MobileDecodeTimeoutMilliseconds);
        var testToken = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var destination = Path.Combine(directory.Path, "converted.wav");
        await File.WriteAllBytesAsync(destination, _previousOutput, testToken);
        var encoded = MobileAudioTestFixtures.Amr();
        var original = encoded.ToArray();
        var decoded = PcmWave(8000, 1);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource? deadline = null;
        string? preparedInput = null;
        string? stagedOutput = null;
        var drained = false;

        // The running task observes cancellation immediately but retains child-owned reads until explicit drainage.
        async Task<AudioProcessResult> Run(ProcessStartInfo info, CancellationToken processToken)
        {
            AssertMobileArguments(info, preparedInput, stagedOutput);
            Assert.Equal(encoded, await File.ReadAllBytesAsync(preparedInput, testToken));
            await File.WriteAllBytesAsync(stagedOutput, decoded, testToken);
            using var registration = processToken.Register(() => cancellationObserved.TrySetResult());
            entered.TrySetResult();
            await drain.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            drained = true;
            processToken.ThrowIfCancellationRequested();
            return new AudioProcessResult(0, string.Empty);
        }

        // The caller lends the runner only a final decode boundary; the production converter retains all prepared ownership.
        bool Decode(string input, string output, out string error, CancellationToken token)
        {
            preparedInput = input;
            stagedOutput = output;
            return StrictFfmpegAudioConverter.RunMobileFfmpeg(input, output, "AMR", out error,
                findFfmpeg: _ => "fake decoder executable", runProcess: Run,
                createDeadline: () => deadline = new CancellationTokenSource(), cancellationToken: token);
        }

        var conversion = Task.Run(() => MobileAudioFormatSupport.ConvertToWav(
            "AMR", encoded, "converted", directory.Path, Decode, caller.Token), testToken);
        AudioConvertResult? result = null;
        Exception? completionError;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            Assert.NotNull(deadline);
            await deadline.CancelAsync();
            await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            if (cancelCaller)
            {
                await caller.CancelAsync();
            }
            Assert.False(conversion.IsCompleted);
            Assert.False(drained);
            Assert.True(File.Exists(preparedInput));
            Assert.True(File.Exists(stagedOutput));
            AssertReadProtection(preparedInput);
            Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, testToken));
        }
        finally
        {
            drain.TrySetResult();
            completionError = await Record.ExceptionAsync(async () =>
            {
                result = await conversion.WaitAsync(TimeSpan.FromSeconds(10), testToken);
            });
        }

        Assert.True(drained);
        if (cancelCaller)
        {
            var error = Assert.IsAssignableFrom<OperationCanceledException>(completionError);
            Assert.Equal(caller.Token, error.CancellationToken);
        }
        else
        {
            Assert.Null(completionError);
            Assert.NotNull(result);
            Assert.False(result.Success);
            Assert.Equal("ffmpeg timed out decoding AMR", result.ErrorMessage);
        }
        Assert.Equal(original, encoded);
        Assert.Equal(_previousOutput, await File.ReadAllBytesAsync(destination, testToken));
        AssertRetiredStages(preparedInput, stagedOutput);
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
        Assert.NotNull(deadline);
        Assert.Throws<ObjectDisposedException>(() => deadline.Cancel());
    }

    /// <summary>Returns one exact original mobile fixture without involving a parser or external decoder.</summary>
    /// <param name="format">The supported fixture identity.</param>
    /// <param name="recovered">Whether MP3 includes its original bounded recovery carrier.</param>
    /// <returns>A fresh independently mutable encoded carrier.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The fixture identity is not supported.</exception>
    private static byte[] Carrier(string format, bool recovered = false) => format switch
    {
        "AMR" => MobileAudioTestFixtures.Amr(),
        "OGG" => MobileAudioTestFixtures.Vorbis(),
        "MP3" when recovered => MobileAudioTestFixtures.RecoveredMp3(),
        "MP3" => MobileAudioTestFixtures.RawMp3(),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    /// <summary>Creates a small complete PCM16 WAV with independently known samples for the substituted final decoder.</summary>
    /// <param name="rate">The PCM rate used to test authored-format validation.</param>
    /// <param name="channels">The interleaved channel count, either one or two.</param>
    /// <returns>A fresh complete header and four exact signed PCM16 values.</returns>
    private static byte[] PcmWave(int rate, int channels)
    {
        using var stream = new MemoryStream();
        WavWriter.WritePcm16Header(stream, rate, channels, _decodedSamples.Length / channels);
        Span<byte> encoded = stackalloc byte[2];
        foreach (var sample in _decodedSamples)
        {
            BinaryPrimitives.WriteInt16LittleEndian(encoded, sample);
            stream.Write(encoded);
        }
        return stream.ToArray();
    }

    /// <summary>Checks native process arguments, literal path handling and the shared redirected-error ownership policy.</summary>
    /// <param name="info">The actual process configuration produced by the mobile runner.</param>
    /// <param name="input">The exact protected encoded payload path.</param>
    /// <param name="output">The transactional PCM stage path.</param>
    private static void AssertMobileArguments(ProcessStartInfo info, string input, string output)
    {
        string[] expected = ["-y", "-xerror", "-nostdin", "-loglevel", "error", "-i", input,
            "-map", "0:a:0", "-vn", "-c:a", "pcm_s16le", "-f", "wav", output];
        Assert.Equal(expected, info.ArgumentList);
        Assert.Equal(string.Empty, info.Arguments);
        Assert.False(info.UseShellExecute);
        Assert.False(info.RedirectStandardInput);
        Assert.False(info.RedirectStandardOutput);
        Assert.True(info.RedirectStandardError);
        Assert.True(info.CreateNoWindow);
    }

    /// <summary>Checks Windows' retained read handle while the substituted decoder still owns a prepared input pathname.</summary>
    /// <param name="path">The immutable encoded input which must remain readable and protected until decoder drainage.</param>
    private static void AssertReadProtection(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<IOException>(() =>
            {
                using var exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            });
        }
    }

    /// <summary>Checks exact prepared-input retirement and transactional output-stage cleanup after conversion has drained.</summary>
    /// <param name="input">The input path observed at the decoder boundary.</param>
    /// <param name="output">The output path observed at the decoder boundary.</param>
    private static void AssertRetiredStages(string? input, string? output)
    {
        Assert.NotNull(input);
        Assert.NotNull(output);
        Assert.False(File.Exists(input));
        Assert.False(Directory.Exists(Path.GetDirectoryName(input)));
        Assert.False(File.Exists(output));
    }

    /// <summary>Removes only this test's exact transactional stage after its intentionally retained handle is released.</summary>
    /// <param name="path">The concrete stage path observed at the decoder boundary.</param>
    /// <param name="directory">The isolated test-owned output directory.</param>
    private static void DeleteOwnedStage(string path, string directory)
    {
        var resolved = Path.GetFullPath(path);
        Assert.Equal(Path.GetFullPath(directory), Path.GetDirectoryName(resolved));
        var name = Path.GetFileName(resolved);
        Assert.StartsWith(".converted.wav.", name, StringComparison.Ordinal);
        Assert.EndsWith(".tmp", name, StringComparison.Ordinal);
        File.Delete(resolved);
    }
}
