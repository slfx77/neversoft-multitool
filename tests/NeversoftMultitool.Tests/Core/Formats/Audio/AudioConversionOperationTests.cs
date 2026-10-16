using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks actual common conversion against synthetic rates, retained bytes, companions and cancellation.</summary>
public sealed class AudioConversionOperationTests
{
    /// <summary>The actual shared GUI/CLI operation streams HWAS from physical, renamed and archived sources.</summary>
    /// <param name="asynchronous">Whether the registered worker or conditional synchronous handler executes.</param>
    /// <param name="route">The source shape and original-name behavior to preserve.</param>
    /// <param name="channels">The authored channel count retained in the WAV.</param>
    /// <returns>Completion after exact WAV, bounded cursor and borrowed-source assertions.</returns>
    [Theory]
    [InlineData(false, "archive", 1)]
    [InlineData(true, "archive", 1)]
    [InlineData(false, "forward", 2)]
    [InlineData(true, "forward", 2)]
    [InlineData(false, "physical", 1)]
    [InlineData(true, "physical", 1)]
    [InlineData(false, "renamed", 2)]
    [InlineData(true, "renamed", 2)]
    public async Task HwasSourceOperationPreservesExactWaveAndBoundedInput(bool asynchronous, string route, int channels)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = BuildHwasPayload(16401, 8192, channels);
        var reference = Path.Combine(directory.Path, "reference");
        Assert.True(NdsAudioDecoder.ConvertToWav(bytes, "expected", reference).Success);
        var originalPath = Path.Combine(directory.Path, "original.hwas");
        var physical = route is "physical" or "renamed";
        if (physical)
        {
            await File.WriteAllBytesAsync(originalPath, bytes, TestContext.Current.CancellationToken);
        }
        using var observed = new LatePlatformAudioTestStream(bytes, seekable: route != "forward");
        Stream? opened = null;
        using var source = new WavePassThroughTestSource("original.hwas", () =>
            opened = physical ? File.OpenRead(originalPath) : observed, physical ? originalPath : null);
        var stem = route == "renamed" ? "different.output" : "original";
        var request = new AudioConversionRequest(source, source.EntryName, "HWAS", directory.Path, stem);

        var result = asynchronous
            ? await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert.hwas", request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(reference, "expected.wav"), TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(Path.Combine(directory.Path, stem + ".wav"), TestContext.Current.CancellationToken));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.NotNull(opened);
        Assert.False(opened.CanRead);
        if (!physical)
        {
            Assert.True(observed.Closed);
            Assert.InRange(observed.MaximumRequestedBytes, 1, 64 * 1024);
            Assert.Equal(route == "forward" ? bytes.Length : 512 + 16401, observed.BytesRead);
            Assert.Equal(0, observed.MetadataReads);
        }
        if (physical)
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(originalPath, TestContext.Current.CancellationToken));
        }
    }

    /// <summary>Explicit HWAS bytes retain precedence over unavailable original streams and physical names.</summary>
    /// <param name="asynchronous">Whether the registered worker or synchronous dispatcher executes.</param>
    /// <returns>Completion after exact output and zero original-access assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HwasPreparedPayloadCannotOpenOriginal(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = BuildHwasPayload(65, 64, 2);
        var original = bytes.ToArray();
        using var source = new WavePassThroughTestSource("original.hwas", () =>
            throw new InvalidOperationException("Prepared HWAS must not open its source."),
            Path.Combine(directory.Path, "absent", "original.hwas"));
        var request = new AudioConversionRequest(source, source.EntryName, "HWAS", directory.Path, "prepared") { Payload = bytes };

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperations.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(original, bytes);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(22019, ReadWaveRate(Path.Combine(directory.Path, "prepared.wav")));
    }

    /// <summary>Streaming HWAS keeps original malformed, foreign and empty results without creating output directories.</summary>
    /// <param name="variant">The single original admission rule or empty/foreign content to exercise.</param>
    [Theory]
    [InlineData("block")]
    [InlineData("rate")]
    [InlineData("channels")]
    [InlineData("stored")]
    [InlineData("payload")]
    [InlineData("foreign")]
    [InlineData("empty")]
    public void HwasSourceOperationKeepsOriginalAdmissionResults(string variant)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = BuildHwasPayload(variant == "empty" ? 0 : 17, 64, 1);
        switch (variant)
        {
            case "block": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 63); break;
            case "rate": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 0); break;
            case "channels": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 3); break;
            case "stored": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), 0); break;
            case "payload": BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), bytes.Length); break;
            case "foreign": bytes[0] = 0; break;
        }
        var expected = NdsAudioDecoder.ConvertToWav(bytes, "expected", Path.Combine(directory.Path, "legacy"));
        using var cursor = new LatePlatformAudioTestStream(bytes);
        using var source = new WavePassThroughTestSource("broken.hwas", () => cursor);
        var output = Path.Combine(directory.Path, "not-created");

        var result = AudioConversionOperations.Execute(
            new AudioConversionRequest(source, source.EntryName, "HWAS", output, "planned"), TestContext.Current.CancellationToken);

        Assert.Equal(expected.Success, result.Success);
        Assert.Equal(expected.Skipped, result.Skipped);
        Assert.Equal(expected.ErrorMessage, result.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, result.SamplesWritten);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>The actual HWAS operation retains the existing PCM size cap before reading any payload or opening output.</summary>
    /// <returns>Completion after header-only admission, original error formatting and borrowed-source assertions.</returns>
    [Fact]
    public async Task HwasSourceOperationRejectsExistingPcmLimitBeforePayloadOrOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = BuildHwasPayload(0, 16384, 1);
        var dataBytes = Array.MaxLength / 4 + 1;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), dataBytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), dataBytes);
        using var cursor = new LatePlatformAudioTestStream(bytes) { DeclaredLength = 512L + dataBytes };
        using var source = new WavePassThroughTestSource("oversized.hwas", () => cursor);
        var output = Path.Combine(directory.Path, "not-created");

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, source.EntryName, "HWAS", output, "oversized"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.StartsWith($"PCM16 payload requires {(long)dataBytes * 4} bytes, exceeding the runtime byte-array limit.",
            result.ErrorMessage);
        Assert.EndsWith("(Parameter 'samples')", result.ErrorMessage);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(512, cursor.BytesRead);
        Assert.True(cursor.Closed);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>Cancellation after real payload reading preserves the original destination and original token.</summary>
    /// <returns>Completion after staged output is retired without publishing incomplete PCM.</returns>
    [Fact]
    public async Task HwasPayloadCancellationPreservesDestinationAndToken()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = BuildHwasPayload(16385, 16384, 1);
        long read = 0;
        using var cursor = new LatePlatformAudioTestStream(bytes)
        {
            AfterRead = () =>
            {
                read += 7;
                if (read > 512 + 4096 + 128)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("cancel.hwas", () => cursor);
        var destination = Path.Combine(directory.Path, "kept.wav");
        byte[] prior = [1, 9, 8, 4];
        await File.WriteAllBytesAsync(destination, prior, TestContext.Current.CancellationToken);
        var request = new AudioConversionRequest(source, source.EntryName, "HWAS", directory.Path, "kept");

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AudioConversionOperation().ExecuteAsync(request, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.BytesRead > 512 + 4096);
        Assert.Equal(prior, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFiles(directory.Path)));
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Original read failures remain exceptions rather than ordinary malformed-codec results.</summary>
    /// <returns>Completion after exact failure identity and original-owner assertions.</returns>
    [Fact]
    public async Task HwasSourceReadFailurePreservesOriginalIdentity()
    {
        using var directory = new AudioConversionTestDirectory();
        var failure = new IOException("original HWAS cursor failed");
        using var cursor = new LatePlatformAudioTestStream(BuildHwasPayload(65, 64, 1)) { ReadFailure = failure };
        using var source = new WavePassThroughTestSource("fault.hwas", () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, source.EntryName, "HWAS", directory.Path, "failed"),
            TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>A failed final cursor close preserves published output and a retry handle without rerunning conversion.</summary>
    /// <returns>Completion after retrying only the exact failed input owner.</returns>
    [Fact]
    public async Task HwasFinalInputFailureRetainsSuccessAndCleanupOnlyRetry()
    {
        using var directory = new AudioConversionTestDirectory();
        var close = new IOException("original HWAS close failed");
        using var cursor = new LatePlatformAudioTestStream(BuildHwasPayload(65, 64, 1))
        {
            CloseFailure = close, CloseFailuresRemaining = 1
        };
        using var source = new WavePassThroughTestSource("close.hwas", () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, source.EntryName, "HWAS", directory.Path, "completed"),
            TestContext.Current.CancellationToken));

        Assert.Same(close, actual);
        Assert.True(Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]).Success);
        Assert.Equal(22019, ReadWaveRate(Path.Combine(directory.Path, "completed.wav")));
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Content-based NDS dispatch survives mismatched canonical labels without restoring a byte-array fallback.</summary>
    /// <param name="format">The actual source content.</param>
    /// <param name="label">The independently supplied canonical NDS operation label.</param>
    /// <returns>Completion after exact legacy PCM and original stream-retirement assertions.</returns>
    [Theory]
    [InlineData("SWAV", "HWAS")]
    [InlineData("STRM", "HWAS")]
    [InlineData("HWAS", "SWAV")]
    [InlineData("HWAS", "STRM")]
    [InlineData("SWAV", "STRM")]
    [InlineData("STRM", "SWAV")]
    public async Task NdsLabelKeepsOriginalContentDispatch(string format, string label)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = format switch
        {
            "SWAV" => BuildSwavPayload(0, 4, 16),
            "STRM" => BuildStrmPayload(0, 1),
            _ => BuildHwasPayload(65, 64, 1)
        };
        var reference = Path.Combine(directory.Path, "reference");
        Assert.True(NdsAudioDecoder.ConvertToWav(bytes, "expected", reference).Success);
        using var cursor = new LatePlatformAudioTestStream(bytes);
        using var source = new WavePassThroughTestSource("mislabeled." + label.ToLowerInvariant(), () => cursor);

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert." + label.ToLowerInvariant(),
            new AudioConversionRequest(source, source.EntryName, label, directory.Path, "compatible"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(reference, "expected.wav"), TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(Path.Combine(directory.Path, "compatible.wav"), TestContext.Current.CancellationToken));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Actual Nitro operations preserve exact PCM across formats, channels, source shapes and authored large blocks.</summary>
    /// <param name="asynchronous">Whether registered asynchronous execution or the existing synchronous handler is used.</param>
    /// <param name="format">The canonical registered Nitro format label.</param>
    /// <param name="waveType">PCM8, PCM16 or ADPCM as authored in the source.</param>
    /// <param name="channels">One for SWAV, or the original one/two STRM channel count.</param>
    /// <param name="route">Archive, forward-only, physical, renamed or one-byte-short source shape.</param>
    /// <returns>Completion after exact legacy WAV, bounded reads and original source ownership checks.</returns>
    [Theory]
    [InlineData(false, "SWAV", 0, 1, "archive")]
    [InlineData(true, "SWAV", 1, 1, "forward")]
    [InlineData(false, "SWAV", 2, 1, "physical")]
    [InlineData(true, "STRM", 0, 1, "archive")]
    [InlineData(false, "STRM", 0, 2, "forward")]
    [InlineData(true, "STRM", 1, 1, "physical")]
    [InlineData(false, "STRM", 1, 2, "archive")]
    [InlineData(true, "STRM", 2, 1, "archive")]
    [InlineData(false, "STRM", 2, 2, "renamed")]
    [InlineData(true, "STRM", 2, 2, "short-tail")]
    public async Task NitroSourceOperationPreservesExactPcmAndBoundedInput(bool asynchronous, string format,
        int waveType, int channels, string route)
    {
        using var directory = new AudioConversionTestDirectory();
        var swavHeaderBytes = route == "forward" ? 40 : 16;
        var bytes = format == "SWAV" ? BuildSwavPayload(waveType, 16408, swavHeaderBytes)
            : BuildStrmPayload(waveType, channels, route == "short-tail");
        var reference = Path.Combine(directory.Path, "reference");
        Assert.True(NdsAudioDecoder.ConvertToWav(bytes, "expected", reference).Success);
        var name = "original." + format.ToLowerInvariant();
        var originalPath = Path.Combine(directory.Path, name);
        var physical = route is "physical" or "renamed";
        if (physical)
        {
            await File.WriteAllBytesAsync(originalPath, bytes, TestContext.Current.CancellationToken);
        }
        using var observed = new LatePlatformAudioTestStream(bytes, seekable: route != "forward");
        Stream? opened = null;
        using var source = new WavePassThroughTestSource(name, () =>
            opened = physical ? File.OpenRead(originalPath) : observed, physical ? originalPath : null);
        var stem = route == "renamed" ? "different.output" : "original";
        var request = new AudioConversionRequest(source, name, format, directory.Path, stem);

        var result = asynchronous
            ? await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
                "audio.convert." + format.ToLowerInvariant(), request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(reference, "expected.wav"), TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(Path.Combine(directory.Path, stem + ".wav"), TestContext.Current.CancellationToken));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.NotNull(opened);
        Assert.False(opened.CanRead);
        if (!physical)
        {
            Assert.True(observed.Closed);
            Assert.InRange(observed.MaximumRequestedBytes, 1, 64 * 1024);
            Assert.Equal(0, observed.MetadataReads);
        }
        else
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(originalPath, TestContext.Current.CancellationToken));
        }
    }

    /// <summary>Prepared Nitro bytes bypass unavailable original streams and keep the existing byte API's output.</summary>
    /// <param name="format">The canonical registered Nitro interpretation.</param>
    /// <returns>Completion after exact prepared output and zero original source access.</returns>
    [Theory]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    public async Task NitroPreparedPayloadCannotOpenOriginal(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = format == "SWAV" ? BuildSwavPayload(2, 32, 40) : BuildStrmPayload(1, 2);
        var unchanged = bytes.ToArray();
        var reference = Path.Combine(directory.Path, "reference");
        Assert.True(NdsAudioDecoder.ConvertToWav(bytes, "expected", reference).Success);
        var name = "original." + format.ToLowerInvariant();
        using var source = new WavePassThroughTestSource(name, () =>
            throw new InvalidOperationException("Prepared Nitro must not open the source."), Path.Combine(directory.Path, "absent", name));
        var request = new AudioConversionRequest(source, name, format, directory.Path, "prepared") { Payload = bytes };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert." + format.ToLowerInvariant(), request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(unchanged, bytes);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(reference, "expected.wav"), TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(Path.Combine(directory.Path, "prepared.wav"), TestContext.Current.CancellationToken));
    }

    /// <summary>Malformed and zero-frame Nitro inputs retain the byte decoder's ordered result before output creation.</summary>
    /// <param name="format">The canonical Nitro source route.</param>
    /// <param name="variant">An invalid rate, ordinary empty stream or accepted header with a later invalid block start.</param>
    [Theory]
    [InlineData("SWAV", "rate")]
    [InlineData("STRM", "rate")]
    [InlineData("SWAV", "empty")]
    [InlineData("STRM", "empty")]
    [InlineData("STRM", "late-start")]
    public void NitroSourceOperationKeepsMalformedAndEmptyResults(string format, string variant)
    {
        using var directory = new AudioConversionTestDirectory();
        var swavPayloadBytes = variant == "empty" ? 0 : 4;
        var bytes = format == "SWAV" ? BuildSwavPayload(0, swavPayloadBytes, 16)
            : BuildStrmPayload(0, 1);
        if (variant == "rate")
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(format == "SWAV" ? 26 : 28), 0);
        }
        else if (format == "STRM")
        {
            Array.Resize(ref bytes, variant == "late-start" ? 65 : 64);
            bytes[26] = variant == "late-start" ? (byte)2 : (byte)1;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 64);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), variant == "late-start" ? 2u : 1u);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), 0);
        }
        var expected = NdsAudioDecoder.ConvertToWav(bytes, "expected", Path.Combine(directory.Path, "legacy"));
        using var cursor = new LatePlatformAudioTestStream(bytes);
        using var source = new WavePassThroughTestSource("invalid." + format.ToLowerInvariant(), () => cursor);
        var output = Path.Combine(directory.Path, "not-created");

        var result = AudioConversionOperations.Execute(
            new AudioConversionRequest(source, source.EntryName, format, output, "planned"), TestContext.Current.CancellationToken);

        Assert.Equal(expected.Success, result.Success);
        Assert.Equal(expected.Skipped, result.Skipped);
        Assert.Equal(expected.ErrorMessage, result.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, result.SamplesWritten);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Both Nitro families preserve an existing WAV when cancellation interrupts actual payload delivery.</summary>
    /// <param name="format">The canonical Nitro source route.</param>
    /// <returns>Completion after original-token cancellation and transactional output retirement.</returns>
    [Theory]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    public async Task NitroPayloadCancellationPreservesDestinationAndToken(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = format == "SWAV" ? BuildSwavPayload(2, 32772, 40) : BuildStrmPayload(2, 2);
        using var cursor = new LatePlatformAudioTestStream(bytes, allowRead: (position, _) =>
        {
            if (position > 8192)
            {
                cancellation.Cancel();
            }
            return true;
        });
        using var source = new WavePassThroughTestSource("cancel." + format.ToLowerInvariant(), () => cursor);
        var destination = Path.Combine(directory.Path, "kept.wav");
        byte[] prior = [8, 4, 2, 1];
        await File.WriteAllBytesAsync(destination, prior, TestContext.Current.CancellationToken);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AudioConversionOperation().ExecuteAsync(
                new AudioConversionRequest(source, source.EntryName, format, directory.Path, "kept"), cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(prior, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFiles(directory.Path)));
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Nitro conversion retains published success and only retries a failed original input close.</summary>
    /// <param name="format">The canonical Nitro source route.</param>
    /// <returns>Completion after cleanup-only retry without another source opening or conversion.</returns>
    [Theory]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    public async Task NitroFinalInputFailureRetainsPublishedSuccess(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        var close = new IOException("Original Nitro input close failed.");
        var bytes = format == "SWAV" ? BuildSwavPayload(0, 32, 16) : BuildStrmPayload(0, 2);
        using var cursor = new LatePlatformAudioTestStream(bytes) { CloseFailure = close, CloseFailuresRemaining = 1 };
        using var source = new WavePassThroughTestSource("close." + format.ToLowerInvariant(), () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, source.EntryName, format, directory.Path, "completed"),
            TestContext.Current.CancellationToken));

        Assert.Same(close, actual);
        Assert.True(Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]).Success);
        Assert.Equal(22050, ReadWaveRate(Path.Combine(directory.Path, "completed.wav")));
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.Equal(2, cursor.DisposeAttempts);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Virtual Nitro extents retain the PCM output cap without reading payload or allocating complete samples.</summary>
    /// <param name="format">The canonical Nitro source route.</param>
    /// <returns>Completion after the original output-limit failure with only bounded metadata reads.</returns>
    [Theory]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    public async Task NitroSourceOperationRetainsPcmLimitBeforePayload(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        byte[] bytes;
        long declaredLength;
        long samples;
        if (format == "SWAV")
        {
            bytes = BuildSwavPayload(0, 4, 492);
            Array.Resize(ref bytes, 512);
            var payloadBytes = (Array.MaxLength / 2 + 4) / 4 * 4;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(496), checked((uint)(20 + payloadBytes)));
            // The wave-info fields follow the DATA header at 492 and end at byte512.
            bytes[500] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(502), 22050);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(506), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(508), (uint)(payloadBytes / 4));
            samples = payloadBytes;
            declaredLength = 512L + payloadBytes;
        }
        else
        {
            bytes = BuildStrmPayload(0, 1);
            Array.Resize(ref bytes, 512);
            var frames = Array.MaxLength / 2 + 1;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36), (uint)frames);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 512);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), (uint)frames);
            samples = frames;
            declaredLength = 513;
        }
        using var cursor = new LatePlatformAudioTestStream(bytes) { DeclaredLength = declaredLength };
        using var source = new WavePassThroughTestSource("oversized." + format.ToLowerInvariant(), () => cursor);
        var output = Path.Combine(directory.Path, "not-created");

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, source.EntryName, format, output, "oversized"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.StartsWith($"PCM16 payload requires {samples * sizeof(short)} bytes, exceeding the runtime byte-array limit.",
            result.ErrorMessage);
        Assert.EndsWith("(Parameter 'samples')", result.ErrorMessage);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
        Assert.InRange(cursor.BytesRead, 1, 600);
    }

    /// <summary>Unprepared late-platform dispatch probes one original occurrence without falling back to a complete byte array.</summary>
    /// <param name="asynchronous">Whether the asynchronous handler or existing synchronous dispatcher is used.</param>
    /// <returns>Completion after strict unsupported-content and borrowed-owner assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LatePlatformSourceDispatchKeepsStrictGateAndBorrowedSource(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new LatePlatformAudioTestStream("foreign"u8.ToArray());
        using var source = new LatePlatformAudioTestSource("voice.wav.ps3", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "PS3 FSB3", directory.Path, "renamed");
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Skipped);
        Assert.Equal("Not an exact supported .wav.ps3/.wav.xen audio payload", result.ErrorMessage);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>Explicit late-platform bytes retain precedence over unavailable original source cursors.</summary>
    /// <param name="asynchronous">Whether the asynchronous handler or existing synchronous dispatcher is used.</param>
    /// <returns>Completion after exact payload preservation and zero source-access assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LatePlatformPreparedPayloadCannotOpenSource(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new LatePlatformAudioTestSource("voice.wav.ps3", () =>
            throw new InvalidOperationException("Explicit payload must not open the source."));
        var payload = "foreign"u8.ToArray();
        var original = payload.ToArray();
        var request = new AudioConversionRequest(source, source.EntryName, "PS3 FSB3", directory.Path, "prepared")
        {
            Payload = payload
        };
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Skipped);
        Assert.Equal("Not an exact supported .wav.ps3/.wav.xen audio payload", result.ErrorMessage);
        Assert.Equal(original, payload);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>The actual conditional dispatcher and asynchronous handler stream an unprepared archive PMF.</summary>
    /// <param name="asynchronous">Whether the existing asynchronous operation entry point is used.</param>
    /// <returns>Completion after exact skipped-result and borrowed-source assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PmfSourceRouteKeepsVideoOnlyResultAndBorrowedSource(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new MemoryStream(PsmfTestBuilder.CreateVideoOnly(), writable: false);
        using var source = new WavePassThroughTestSource("original.PMF", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "PMF", directory.Path, "renamed");
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Skipped);
        Assert.Equal("PSMF contains no ATRAC3+ audio stream", result.ErrorMessage);
        Assert.False(cursor.CanRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>Explicit PMF payloads win over unavailable physical paths and stream factories.</summary>
    /// <param name="asynchronous">Whether the asynchronous or conditional synchronous dispatcher is used.</param>
    /// <returns>Completion after prepared-payload precedence and output assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PmfPreparedPayloadCannotOpenSource(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new WavePassThroughTestSource("original.pmf",
            () => throw new InvalidOperationException("Prepared PMF must not open its source."),
            System.IO.Path.Combine(directory.Path, "absent", "original.pmf"));
        var payload = PsmfTestBuilder.CreateVideoOnly();
        var original = payload.ToArray();
        var request = new AudioConversionRequest(source, source.EntryName, "PMF", directory.Path, "prepared")
        {
            Payload = payload
        };
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Skipped);
        Assert.Equal("PSMF contains no ATRAC3+ audio stream", result.ErrorMessage);
        Assert.Equal(original, payload);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>Pre-canceled PMF dispatch cannot access its original source or create a destination.</summary>
    /// <param name="asynchronous">Whether the asynchronous handler or conditional synchronous dispatcher is used.</param>
    /// <returns>Completion after original-token and zero-access assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PmfPreCanceledDispatchHasNoSourceOrOutputAccess(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var source = new WavePassThroughTestSource("cancel.pmf",
            () => throw new InvalidOperationException("Canceled PMF must not open its source."));
        var output = System.IO.Path.Combine(directory.Path, "not-created");
        var request = new AudioConversionRequest(source, source.EntryName, "PMF", output, "cancel");

        var actual = asynchronous
            ? await Assert.ThrowsAsync<OperationCanceledException>(() =>
                new AudioConversionOperation().ExecuteAsync(request, cancellation.Token))
            : Assert.Throws<OperationCanceledException>(() => AudioConversionOperations.Execute(request, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Registered VAB execution preserves authored GUI rates and explicit CLI defaults without owning its source.</summary>
    /// <param name="rate">The effective rate already selected by the caller.</param>
    /// <param name="expectedRate">The actual rate required in the exported sample header.</param>
    /// <returns>Completion after production registry conversion and borrowed-input assertions.</returns>
    [Theory]
    [InlineData(0, 44100)]
    [InlineData(11025, 11025)]
    public async Task Registry_VabPreservesEffectiveRateAndBorrowedSource(int rate, int expectedRate)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = SfxTestBuilder.CreateVab([16]);
        var original = bytes.ToArray();
        using var source = new AudioConversionTestSource("registered.vab", bytes);
        var request = new AudioConversionRequest(source, source.EntryName, "VAB", directory.Path, "planned", rate);

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.vab", request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(expectedRate, ReadWaveRate(Path.Combine(directory.Path, "planned", "001.wav")));
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(original, bytes);
    }

    /// <summary>Registered WAVE copying retains every source byte and admits the existing mixed-case prepared route.</summary>
    /// <param name="prepared">Whether already-prepared bytes must win over an absent physical source.</param>
    /// <returns>Completion after exact container preservation and source/cursor ownership checks.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Registry_WaveCopiesExactBytesAndPreservesCaseAndPayloadAdmission(bool prepared)
    {
        using var directory = new AudioConversionTestDirectory();
        var wave = WavePassThroughTestData.Build();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, writable: false));
        using var source = new WavePassThroughTestSource("original.wav", () => cursor,
            prepared ? Path.Combine(directory.Path, "absent.wav") : null);
        var request = new AudioConversionRequest(source, source.EntryName, prepared ? "wAv" : "WAV",
            directory.Path, "registered") { Payload = prepared ? wave : null };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.copy.wav", request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(wave, await File.ReadAllBytesAsync(Path.Combine(directory.Path, "registered.wav"),
            TestContext.Current.CancellationToken));
        Assert.Equal(prepared ? 0 : 1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(!prepared, cursor.Closed);
    }

    /// <summary>The coalesced dispatcher selects registered managed VAG conversion while preserving prepared bytes and rate.</summary>
    [Fact]
    public void RegisteredDispatcherPreservesPreparedPayloadAndEffectiveRate()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.vag", [1],
            Path.Combine(directory.Path, "absent", "original.vag"));
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", directory.Path, "planned", 32000)
        {
            Payload = new byte[16]
        };

        var result = AudioConversionOperations.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(32000, ReadWaveRate(Path.Combine(directory.Path, "planned.wav")));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Registered format admission rejects foreign requests and preserves pre-cancellation before source or output access.</summary>
    /// <returns>Completion after original token and untouched borrowed-source/destination checks.</returns>
    [Fact]
    public async Task Registry_RejectsForeignFormatAndPreservesOriginalPreCancellation()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.vag", new byte[16]);
        var output = Path.Combine(directory.Path, "not-created");
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", output, "planned");
        var registry = ApplicationOperations.Create();

        var admission = await Assert.ThrowsAsync<ArgumentException>(() =>
            registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>("audio.copy.wav", request,
                TestContext.Current.CancellationToken));
        Assert.Equal("request", admission.ParamName);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>("audio.copy.wav", request,
                cancellation.Token));

        Assert.Equal(cancellation.Token, canceled.CancellationToken);
        Assert.Equal(0, source.Reads);
        Assert.Empty(source.CompanionNames);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Unregistered conditional XMA conversion keeps its legacy missing-companion result and source identity.</summary>
    [Fact]
    public void UnregisteredDispatcherKeepsLegacyConditionalResultAndCompanionNamespace()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original_xma.wad", [1, 2, 3]);
        var output = Path.Combine(directory.Path, "not-created");
        var request = new AudioConversionRequest(source, source.EntryName, "THAW XMA", output, "renamed");

        var result = AudioConversionOperations.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.False(result.Success);
        Assert.Equal("Matching XMA .dat index not found", result.ErrorMessage);
        Assert.Equal("original_xma.dat", Assert.Single(source.CompanionNames));
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>GUI Auto keeps authored tone rates while the explicit CLI default stays 11025.</summary>
    /// <param name="rate">The caller's already-resolved VAB option.</param>
    /// <param name="expectedRate">The rate that must be written into the decoded WAV header.</param>
    [Theory]
    [InlineData(0, 44100)]
    [InlineData(11025, 11025)]
    [InlineData(32000, 32000)]
    public async Task VabPreservesCallerRateAndBorrowedSource(int rate, int expectedRate)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = SfxTestBuilder.CreateVab([16]);
        var original = data.ToArray();
        using var source = new AudioConversionTestSource("original.vab", data);
        var request = new AudioConversionRequest(source, source.EntryName, "VAB", directory.Path, "planned", rate);

        var result = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(expectedRate, ReadWaveRate(System.IO.Path.Combine(directory.Path, "planned", "001.wav")));
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(original, data);
    }

    /// <summary>Prepared payloads cannot reopen a physical name or consume a different archive payload.</summary>
    [Fact]
    public void PreparedPayloadWinsOverSourcePathAndCurrentBytes()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.vag", [1],
            System.IO.Path.Combine(directory.Path, "absent", "original.vag"));
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", directory.Path, "original", 32000)
        {
            Payload = new byte[16]
        };

        var result = AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(32000, ReadWaveRate(System.IO.Path.Combine(directory.Path, "original.wav")));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A physical bank keeps its stream route instead of materializing through the source's byte fallback.</summary>
    [Fact]
    public void PhysicalBankDoesNotReadCompatibilityPayload()
    {
        using var directory = new AudioConversionTestDirectory();
        var input = System.IO.Path.Combine(directory.Path, "original.vab");
        File.WriteAllBytes(input, SfxTestBuilder.CreateVab([16]));
        using var source = new AudioConversionTestSource("original.vab", [1], input);
        var request = new AudioConversionRequest(source, source.EntryName, "VAB", directory.Path, "original", 11025);

        var result = AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(11025, ReadWaveRate(System.IO.Path.Combine(directory.Path, "original", "001.wav")));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>KVAG keeps its authored rate unless the CLI supplies an explicit override.</summary>
    /// <param name="rate">The effective caller option.</param>
    /// <param name="expectedRate">The expected decoded rate.</param>
    [Theory]
    [InlineData(0, 22050)]
    [InlineData(32000, 32000)]
    public void KvagPreservesEffectiveRate(int rate, int expectedRate)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = new byte[16];
        "KVAG"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 22050);
        using var source = new AudioConversionTestSource("original.kvag", data);

        var result = AudioConversionOperation.Execute(new AudioConversionRequest(source, source.EntryName,
            "KVAG", directory.Path, "planned", rate), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(expectedRate, ReadWaveRate(System.IO.Path.Combine(directory.Path, "planned.wav")));
    }

    /// <summary>Archive XMA uses the original bank name for its exact companion lookup, never the output stem.</summary>
    [Fact]
    public void MissingXmaCompanionKeepsSkippedResultAndOriginalIdentity()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original_xma.wad", [1, 2, 3]);
        var output = System.IO.Path.Combine(directory.Path, "not-created");

        var result = AudioConversionOperation.Execute(new AudioConversionRequest(source, source.EntryName,
            "THAW XMA", output, "renamed"), TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.False(result.Success);
        Assert.Equal("Matching XMA .dat index not found", result.ErrorMessage);
        Assert.Equal("original_xma.dat", Assert.Single(source.CompanionNames));
        Assert.Equal(1, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>A source-backed SEQ preserves original companion naming after an unrelated output rename.</summary>
    [Fact]
    public void SeqUsesOriginalCompanionNamespaceAfterOutputRename()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("Song.With.Dots.SEQ", []);
        byte[] seq = [(byte)'p', (byte)'Q', (byte)'E', (byte)'S', 0, 0, 0, 1,
            0x01, 0xE0, 0x07, 0xA1, 0x20, 4, 2, 0, 0xFF, 0x2F, 0];
        var request = new AudioConversionRequest(source, source.EntryName, "SEQ", directory.Path, "renamed")
        {
            Payload = seq
        };

        var result = AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal("No same-stem .vab bank beside the SEQ", result.ErrorMessage);
        Assert.Equal("Song.With.Dots.vab", Assert.Single(source.CompanionNames));
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Already-canceled execution must not open input, consult companions or create a destination.</summary>
    [Fact]
    public async Task PreCanceledExecutionLeavesInputAndOutputUntouched()
    {
        using var directory = new AudioConversionTestDirectory();
        using var source = new AudioConversionTestSource("original.vag", new byte[16]);
        var output = System.IO.Path.Combine(directory.Path, "not-created");
        var request = new AudioConversionRequest(source, source.EntryName, "VAG", output, "planned");
        var token = new CancellationToken(true);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AudioConversionOperation().ExecuteAsync(request, token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, source.Reads);
        Assert.Empty(source.CompanionNames);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>Shared ordered execution retains successful output when the next input returns an ordinary decoder failure.</summary>
    [Fact]
    public async Task SequentialExecutionPreservesSuccessAlongsideDecoderFailure()
    {
        using var directory = new AudioConversionTestDirectory();
        using var good = new AudioConversionTestSource("same.vag", new byte[16]);
        using var bad = new AudioConversionTestSource("same.vag", [1]);
        var requests = new SequentialOperationRequest<AudioConversionRequest, AudioConvertResult>([
            new(good, good.EntryName, "VAG", directory.Path, "first"),
            new(bad, bad.EntryName, "VAG", directory.Path, "second")]);

        var results = await new SequentialOperation<AudioConversionRequest, AudioConvertResult>(new AudioConversionOperation())
            .ExecuteAsync(requests, TestContext.Current.CancellationToken);

        Assert.Equal(2, results.Count);
        Assert.True(results[0].Result.Success);
        Assert.False(results[1].Result.Success);
        Assert.Equal("File too small to contain audio data", results[1].Result.ErrorMessage);
        Assert.Equal(22050, ReadWaveRate(System.IO.Path.Combine(directory.Path, "first.wav")));
        Assert.False(File.Exists(System.IO.Path.Combine(directory.Path, "second.wav")));
        Assert.False(good.Disposed);
        Assert.False(bad.Disposed);
    }

    /// <summary>Builds a loop-flagged mono SWAV with variable DATA offset and trailing non-payload bytes.</summary>
    /// <param name="waveType">The source PCM8/PCM16/ADPCM interpretation.</param>
    /// <param name="payloadBytes">A nonnegative multiple of four describing complete loop words.</param>
    /// <param name="headerBytes">The declared DATA block offset.</param>
    /// <returns>The complete independent Nitro fixture.</returns>
    private static byte[] BuildSwavPayload(int waveType, int payloadBytes, int headerBytes)
    {
        var bytes = new byte[headerBytes + 20 + payloadBytes + 16];
        "SWAV"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), checked((ushort)headerBytes));
        "DATA"u8.CopyTo(bytes.AsSpan(headerBytes));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(headerBytes + 4), checked((uint)(20 + payloadBytes)));
        bytes[headerBytes + 8] = (byte)waveType;
        bytes[headerBytes + 9] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(headerBytes + 10), 22050);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(headerBytes + 16), (uint)(payloadBytes / 4));
        for (var index = 0; index < payloadBytes; index++)
        {
            bytes[headerBytes + 20 + index] = unchecked((byte)(index * 13 + 0x67));
        }
        if (waveType == 2 && payloadBytes >= 4)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(headerBytes + 20), -1234);
            bytes[headerBytes + 22] = 5;
            bytes[headerBytes + 23] = 0;
        }
        bytes.AsSpan(headerBytes + 20 + payloadBytes).Fill(0xEE);
        return bytes;
    }

    /// <summary>Builds two authored channel blocks with a partial final block and optional accepted final-byte omission.</summary>
    /// <param name="waveType">PCM8, PCM16 or ADPCM interpretation.</param>
    /// <param name="channels">The original one/two-channel order.</param>
    /// <param name="shortFinalByte">Whether only the final stored channel lacks its last declared byte.</param>
    /// <returns>The complete source with large channel blocks and exact declared frame arithmetic.</returns>
    private static byte[] BuildStrmPayload(int waveType, int channels, bool shortFinalByte = false)
    {
        const int blockBytes = 40008;
        var lastBytes = waveType == 2 ? 10 : 7;
        var blockSamples = waveType switch { 0 => blockBytes, 1 => blockBytes / 2, _ => (blockBytes - 4) * 2 };
        var lastSamples = waveType switch { 0 => lastBytes + 2, 1 => lastBytes / 2 + 2, _ => (lastBytes - 4) * 2 - 1 };
        var bytes = new byte[80 + (blockBytes + lastBytes) * channels - (shortFinalByte ? 1 : 0)];
        "STRM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 16);
        "HEAD"u8.CopyTo(bytes.AsSpan(16));
        bytes[24] = (byte)waveType;
        bytes[25] = 1;
        bytes[26] = (byte)channels;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 22050);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(36), (uint)(blockSamples + lastSamples));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), 80);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(44), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(48), blockBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(52), (uint)blockSamples);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(56), (uint)lastBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), (uint)lastSamples);
        for (var index = 80; index < bytes.Length; index++)
        {
            bytes[index] = unchecked((byte)(index * 13 + 0x67));
        }
        if (waveType == 2)
        {
            for (var block = 0; block < 2; block++)
            {
                for (var channel = 0; channel < channels; channel++)
                {
                    var offset = block == 0 ? 80 + channel * blockBytes : 80 + blockBytes * channels + channel * lastBytes;
                    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset), (short)(1000 * (channel + 1) * (block + 1)));
                    bytes[offset + 2] = (byte)(5 + channel);
                    bytes[offset + 3] = 0;
                }
            }
        }
        return bytes;
    }

    /// <summary>Builds one independent HWAS header with deterministic audio bytes and deliberately nonzero stored padding.</summary>
    /// <param name="payloadBytes">Audio-bearing bytes, excluding padding.</param>
    /// <param name="blockSize">Authored codec reset stride.</param>
    /// <param name="channels">Authored channel count.</param>
    /// <returns>A complete synthetic source with exact original size identities.</returns>
    private static byte[] BuildHwasPayload(int payloadBytes, int blockSize, int channels)
    {
        var stored = (payloadBytes + 511) / 512 * 512;
        var bytes = new byte[512 + stored];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x68776173);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), blockSize);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 22019);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), channels);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), stored);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), payloadBytes);
        for (var index = 0; index < payloadBytes; index++)
        {
            bytes[512 + index] = unchecked((byte)(index * 37 + 0x87));
        }
        bytes.AsSpan(512 + payloadBytes).Fill(0x77);
        return bytes;
    }

    /// <summary>Reads the actual PCM WAV header emitted by conversion.</summary>
    /// <param name="path">The expected output file.</param>
    /// <returns>The serialized sample rate after validating RIFF/WAVE identity.</returns>
    private static int ReadWaveRate(string path)
    {
        var data = File.ReadAllBytes(path);
        Assert.True(data.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(data.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24, 4));
    }
}
