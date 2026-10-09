using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks source-backed WMA admission, staged decoder input, publication and caller ownership without FFmpeg.</summary>
public sealed class WmaSourceConversionTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _outputDirectory;

    /// <summary>Creates one bounded output directory beneath this checkout's existing TestOutput root.</summary>
    /// <param name="paths">The existing assembly fixture; no corpus lookup is performed.</param>
    public WmaSourceConversionTests(TestPaths paths)
    {
        _outputRoot = paths.TestOutputDir ?? throw new InvalidOperationException("TestOutput root was not found.");
        _outputDirectory = Path.Combine(_outputRoot, "wma-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_outputDirectory);
    }

    /// <summary>Removes only this test's verified output directory after all original owners are released.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_outputDirectory, _outputRoot, "wma-source-");

    /// <summary>A fragmented forward-only input reaches the decoder byte-for-byte, including opaque suffix beyond one copy buffer.</summary>
    /// <param name="suffixLength">The independent opaque suffix length after the declared ASF data object.</param>
    [Theory]
    [InlineData(9)]
    [InlineData(131089)]
    public async Task ForwardSourceRetainsExactStagedBytesUntilDecoderCompletes(int suffixLength)
    {
        var original = BuildAsf(suffixLength: suffixLength);
        var expectedWave = WavePassThroughTestData.Build();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(original, false), 997, exposeLength: false);
        using var source = new WavePassThroughTestSource("track.wma", () => cursor);
        string? stagedInput = null;
        string? stagedOutput = null;
        var calls = 0;

        var result = await StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned",
            _outputDirectory, TestContext.Current.CancellationToken, async (input, output, token) =>
            {
                calls++;
                stagedInput = input;
                stagedOutput = output;
                Assert.True(cursor.Closed);
                Assert.False(source.Disposed);
                Assert.Equal(original, await File.ReadAllBytesAsync(input, token));
                await File.WriteAllBytesAsync(output, expectedWave, token);
                Assert.True(File.Exists(input));
                return (true, "");
            });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(1, calls);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.Equal(original.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.Equal(expectedWave, await File.ReadAllBytesAsync(Path.Combine(_outputDirectory, "planned.wav"),
            TestContext.Current.CancellationToken));
        AssertRetired(stagedInput, stagedOutput);
        Assert.Single(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>Malformed containers and video-only ASF never invoke the decoder or replace prior output.</summary>
    /// <param name="videoOnly">Whether framing is valid but contains no admitted audio stream.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedContainerSkipsDecoderAndPreservesDestination(bool videoOnly)
    {
        var data = videoOnly ? BuildAsf(audioStream: false) : new byte[] { 1, 2, 3 };
        var destination = await WriteEarlierOutputAsync();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(data, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("rejected.wma", () => cursor);
        var calls = 0;

        var result = await StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned",
            _outputDirectory, TestContext.Current.CancellationToken, (_, _, _) =>
            {
                calls++;
                return Task.FromResult((false, "Decoder must not be invoked."));
            });

        Assert.False(result.Success);
        Assert.True(result.Skipped);
        Assert.Equal("Not an ASF container with a valid audio stream", result.ErrorMessage);
        Assert.Equal(0, calls);
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        await AssertEarlierOutputAsync(destination);
    }

    /// <summary>A decoder that writes then fails cannot publish its partial output or leak either staged path.</summary>
    /// <param name="throwFailure">Whether the decoder throws instead of returning its ordinary failure tuple.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialDecoderFailurePreservesDestination(bool throwFailure)
    {
        var destination = await WriteEarlierOutputAsync();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildAsf(), false), exposeLength: false);
        using var source = new WavePassThroughTestSource("partial.wma", () => cursor);
        string? stagedInput = null;
        string? stagedOutput = null;

        var result = await StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned",
            _outputDirectory, TestContext.Current.CancellationToken, async (input, output, token) =>
            {
                stagedInput = input;
                stagedOutput = output;
                await File.WriteAllBytesAsync(output, new byte[] { 4, 5, 6 }, token);
                if (throwFailure)
                {
                    throw new IOException("Controlled decoder failure.");
                }
                return (false, "Controlled decoder failure.");
            });

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Contains("Controlled decoder failure.", result.ErrorMessage);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        AssertRetired(stagedInput, stagedOutput);
        await AssertEarlierOutputAsync(destination);
    }

    /// <summary>A decoder success flag cannot publish invalid WAV bytes or replace a previously completed output.</summary>
    [Fact]
    public async Task DecoderSuccessWithInvalidWavePreservesDestination()
    {
        var destination = await WriteEarlierOutputAsync();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildAsf(), false), exposeLength: false);
        using var source = new WavePassThroughTestSource("invalid-output.wma", () => cursor);
        string? stagedInput = null;
        string? stagedOutput = null;

        var result = await StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned",
            _outputDirectory, TestContext.Current.CancellationToken, async (input, output, token) =>
            {
                stagedInput = input;
                stagedOutput = output;
                await File.WriteAllBytesAsync(output, new byte[] { 82, 73, 70, 70 }, token);
                return (true, "");
            });

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal("ffmpeg produced no playable WAV audio", result.ErrorMessage);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
        AssertRetired(stagedInput, stagedOutput);
        await AssertEarlierOutputAsync(destination);
    }

    /// <summary>Cancellation before admission preserves the original token and never opens the caller's source.</summary>
    [Fact]
    public async Task PreCancelledRequestDoesNotOpenSource()
    {
        var destination = await WriteEarlierOutputAsync();
        using var source = new WavePassThroughTestSource("cancel.wma", () => throw new IOException("Unexpected open."));
        var token = new CancellationToken(true);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned", _outputDirectory, token));

        Assert.Equal(token, failure.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        await AssertEarlierOutputAsync(destination);
    }

    /// <summary>Mid-read cancellation closes the original cursor and prevents decoder admission and publication.</summary>
    [Fact]
    public async Task SourceCancellationKeepsOriginalTokenAndDestination()
    {
        var destination = await WriteEarlierOutputAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildAsf(), false), exposeLength: false)
        {
            AfterRead = count =>
            {
                if (count >= 140)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("cancel.wma", () => cursor);
        var calls = 0;

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned", _outputDirectory,
                cancellation.Token, (_, _, _) =>
                {
                    calls++;
                    return Task.FromResult((false, "Unexpected decoder."));
                }));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, calls);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        await AssertEarlierOutputAsync(destination);
    }

    /// <summary>Cancellation after a partial decoder write retires private inputs and retains the earlier destination.</summary>
    [Fact]
    public async Task DecoderCancellationRetiresBothStages()
    {
        var destination = await WriteEarlierOutputAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildAsf(), false), exposeLength: false);
        using var source = new WavePassThroughTestSource("cancel.wma", () => cursor);
        string? stagedInput = null;
        string? stagedOutput = null;

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned", _outputDirectory,
                cancellation.Token, async (input, output, token) =>
                {
                    stagedInput = input;
                    stagedOutput = output;
                    await File.WriteAllBytesAsync(output, new byte[] { 4, 5, 6 }, token);
                    await cancellation.CancelAsync();
                    token.ThrowIfCancellationRequested();
                    return (true, "");
                }));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        AssertRetired(stagedInput, stagedOutput);
        await AssertEarlierOutputAsync(destination);
    }

    /// <summary>Source open and mid-read failures preserve exception identity instead of becoming decoder-result errors.</summary>
    /// <param name="failOpening">Whether the original source fails before returning its owned cursor.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceIoFailureRetainsOriginalException(bool failOpening)
    {
        var destination = await WriteEarlierOutputAsync();
        var expected = new IOException("Original WMA source failure.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildAsf(), false), exposeLength: false)
        {
            ReadFailure = expected,
            FailAfterBytes = 140
        };
        using var source = new WavePassThroughTestSource("fault.wma", () => failOpening ? throw expected : cursor);

        var failure = await Assert.ThrowsAsync<IOException>(() =>
            StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned", _outputDirectory,
                TestContext.Current.CancellationToken));

        Assert.Same(expected, failure);
        Assert.Equal(!failOpening, cursor.Closed);
        Assert.False(source.Disposed);
        await AssertEarlierOutputAsync(destination);
    }

    /// <summary>Closing the request-owned cursor remains an original source failure while the source object stays borrowed.</summary>
    [Fact]
    public async Task SourceCloseFailureRetainsOriginalException()
    {
        var destination = await WriteEarlierOutputAsync();
        var expected = new IOException("Original WMA cursor close failure.");
        using var cursor = new AudioPlaybackTestStream(0);
        var failOnce = true;
        cursor.BeforeDispose = () =>
        {
            if (failOnce)
            {
                failOnce = false;
                throw expected;
            }
        };
        using var source = new WavePassThroughTestSource("close.wma", () => cursor);

        var failure = await Assert.ThrowsAsync<IOException>(() =>
            StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned", _outputDirectory,
                TestContext.Current.CancellationToken));

        Assert.Same(expected, failure);
        Assert.True(cursor.DisposeAttempts >= 1);
        Assert.False(source.Disposed);
        await AssertEarlierOutputAsync(destination);
    }

    /// <summary>Private-input cleanup must succeed before valid decoder output can replace an earlier destination.</summary>
    [Fact]
    public async Task InputCleanupFailurePreventsPublicationAndPreservesUnexpectedSibling()
    {
        var destination = await WriteEarlierOutputAsync();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildAsf(), false), exposeLength: false);
        using var source = new WavePassThroughTestSource("cleanup.wma", () => cursor);
        string? stagedInput = null;
        string? stagedOutput = null;
        string? marker = null;
        try
        {
            var result = await StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned",
                _outputDirectory, TestContext.Current.CancellationToken, async (input, output, token) =>
                {
                    stagedInput = input;
                    stagedOutput = output;
                    marker = Path.Combine(Path.GetDirectoryName(input)!, "nmt-wma-cleanup-" + Guid.NewGuid().ToString("N"));
                    await File.WriteAllBytesAsync(marker, new byte[] { 91, 92, 93 }, token);
                    await File.WriteAllBytesAsync(output, WavePassThroughTestData.Build(), token);
                    return (true, "");
                });

            Assert.False(result.Success);
            Assert.False(result.Skipped);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.NotNull(stagedInput);
            Assert.NotNull(stagedOutput);
            Assert.NotNull(marker);
            Assert.False(File.Exists(stagedInput));
            Assert.False(File.Exists(stagedOutput));
            Assert.Equal(new byte[] { 91, 92, 93 },
                await File.ReadAllBytesAsync(marker, TestContext.Current.CancellationToken));
            Assert.True(cursor.Closed);
            Assert.False(source.Disposed);
            await AssertEarlierOutputAsync(destination);
        }
        finally
        {
            RemoveCleanupFailureFixture(stagedInput, marker);
        }
    }

    /// <summary>Independent input-cleanup failure annotates the exact caller cancellation instead of replacing it.</summary>
    [Fact]
    public async Task CancellationRetainsIdentityWhenInputCleanupAlsoFails()
    {
        var destination = await WriteEarlierOutputAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var expected = new OperationCanceledException("Original decoder cancellation.", cancellation.Token);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(BuildAsf(), false), exposeLength: false);
        using var source = new WavePassThroughTestSource("cleanup-cancel.wma", () => cursor);
        string? stagedInput = null;
        string? stagedOutput = null;
        string? marker = null;
        try
        {
            var actual = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                StandardAudioFormatSupport.ConvertWindowsMediaToWavAsync(source, "planned", _outputDirectory,
                    cancellation.Token, async (input, output, token) =>
                    {
                        stagedInput = input;
                        stagedOutput = output;
                        marker = Path.Combine(Path.GetDirectoryName(input)!, "nmt-wma-cleanup-" + Guid.NewGuid().ToString("N"));
                        await File.WriteAllBytesAsync(marker, new byte[] { 94, 95, 96 }, token);
                        await File.WriteAllBytesAsync(output, WavePassThroughTestData.Build(), token);
                        await cancellation.CancelAsync();
                        throw expected;
                    }));

            Assert.Same(expected, actual);
            Assert.Equal(cancellation.Token, actual.CancellationToken);
            Assert.True(actual.CancellationToken.IsCancellationRequested);
            Assert.IsAssignableFrom<IOException>(actual.Data["StandardAudioFormatSupport.WmaInputCleanupFailure"]);
            Assert.NotNull(stagedInput);
            Assert.NotNull(stagedOutput);
            Assert.NotNull(marker);
            Assert.False(File.Exists(stagedInput));
            Assert.False(File.Exists(stagedOutput));
            Assert.Equal(new byte[] { 94, 95, 96 },
                await File.ReadAllBytesAsync(marker, TestContext.Current.CancellationToken));
            Assert.True(cursor.Closed);
            Assert.False(source.Disposed);
            await AssertEarlierOutputAsync(destination);
        }
        finally
        {
            RemoveCleanupFailureFixture(stagedInput, marker);
        }
    }

    /// <summary>An explicit payload keeps precedence over an unavailable source in both public operation entry points.</summary>
    /// <param name="asynchronous">Whether the awaited operation API rather than its synchronous compatibility bridge is used.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedPayloadDoesNotOpenSource(bool asynchronous)
    {
        using var source = new WavePassThroughTestSource("absent.wma", () => throw new IOException("Unexpected open."));
        var request = new AudioConversionRequest(source, source.EntryName, "wMa", _outputDirectory, "planned")
        {
            Payload = [1, 2, 3]
        };

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.Equal("Not an ASF container with a valid audio stream", result.ErrorMessage);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>Both operation APIs admit unprepared WMA through OpenRead, with case-insensitive format routing and no FFmpeg.</summary>
    /// <param name="asynchronous">Whether the task-returning operation entry point is selected.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnpreparedOperationUsesStreamedAdmission(bool asynchronous)
    {
        using var cursor = new WavePassThroughTestStream(new MemoryStream(new byte[] { 9, 8, 7 }, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("malformed.wma", () => cursor);
        var request = new AudioConversionRequest(source, source.EntryName, "wMa", _outputDirectory, "planned");

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken)
            : AudioConversionOperation.Execute(request, TestContext.Current.CancellationToken);

        Assert.True(result.Skipped);
        Assert.Equal("Not an ASF container with a valid audio stream", result.ErrorMessage);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
        Assert.Empty(Directory.GetFiles(_outputDirectory));
    }

    /// <summary>Creates the exact earlier output whose bytes every failure must preserve.</summary>
    /// <returns>The owned destination path beneath this test's directory.</returns>
    private async Task<string> WriteEarlierOutputAsync()
    {
        var destination = Path.Combine(_outputDirectory, "planned.wav");
        await File.WriteAllBytesAsync(destination, new byte[] { 71, 72, 73 }, TestContext.Current.CancellationToken);
        return destination;
    }

    /// <summary>Checks earlier output bytes and absence of sibling partial output files.</summary>
    /// <param name="destination">The original destination returned by this test's output helper.</param>
    /// <returns>Completion after reading the small independent byte oracle.</returns>
    private async Task AssertEarlierOutputAsync(string destination)
    {
        Assert.Equal(new byte[] { 71, 72, 73 },
            await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(_outputDirectory)));
    }

    /// <summary>Removes only the injected test sibling and its exact empty private directory after failure observations.</summary>
    /// <param name="input">The runtime input pathname captured from this test's decoder invocation.</param>
    /// <param name="marker">The exact sibling created by this test, or null if the decoder was never reached.</param>
    private static void RemoveCleanupFailureFixture(string? input, string? marker)
    {
        if (marker is null)
        {
            return;
        }
        Assert.NotNull(input);
        var directory = Path.GetDirectoryName(input)!;
        Assert.Equal(directory, Path.GetDirectoryName(marker));
        Assert.StartsWith("nmt-wma-cleanup-", Path.GetFileName(marker), StringComparison.Ordinal);
        File.Delete(marker);
        Directory.Delete(directory, recursive: false);
    }

    /// <summary>Verifies captured private decoder paths have retired, including the input's per-request directory.</summary>
    /// <param name="input">The private input pathname observed only while the decoder owns it.</param>
    /// <param name="output">The private output pathname observed before publication.</param>
    private static void AssertRetired(string? input, string? output)
    {
        Assert.NotNull(input);
        Assert.NotNull(output);
        Assert.False(File.Exists(input));
        Assert.False(File.Exists(output));
        Assert.False(Directory.Exists(Path.GetDirectoryName(input)));
    }

    /// <summary>Authors a small ASF audio/video container followed by deterministic opaque suffix bytes.</summary>
    /// <param name="audioStream">Whether the literal stream identifier is audio rather than video.</param>
    /// <param name="suffixLength">Opaque bytes beyond the final declared data object.</param>
    /// <returns>Independent format bytes, without calling a production parser or writer.</returns>
    private static byte[] BuildAsf(bool audioStream = true, int suffixLength = 9)
    {
        const int filePropertiesOffset = 30;
        const int filePropertiesSize = 104;
        const int streamPropertiesOffset = filePropertiesOffset + filePropertiesSize;
        const int streamPropertiesSize = 94;
        const int headerSize = streamPropertiesOffset + streamPropertiesSize;
        const int dataSize = 58;
        var data = new byte[headerSize + dataSize + suffixLength];
        var fileId = new Guid("5d85149b-f3f4-4ad4-80d7-46dfb3d22143").ToByteArray();
        WriteGuid(data, 0, "75b22630-668e-11cf-a6d9-00aa0062ce6c");
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(16), headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 2);
        data[28] = 1;
        data[29] = 2;
        WriteGuid(data, filePropertiesOffset, "8cabdca1-a947-11cf-8ee4-00c00c205365");
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(filePropertiesOffset + 16), filePropertiesSize);
        fileId.CopyTo(data, filePropertiesOffset + 24);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(filePropertiesOffset + 40), (ulong)data.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(filePropertiesOffset + 56), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(filePropertiesOffset + 64), 30_000_000);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(filePropertiesOffset + 80), 500);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(filePropertiesOffset + 92), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(filePropertiesOffset + 96), 4);
        WriteGuid(data, streamPropertiesOffset, "b7dc0791-a9b7-11cf-8ee6-00c00c205365");
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(streamPropertiesOffset + 16), streamPropertiesSize);
        WriteGuid(data, streamPropertiesOffset + 24, audioStream
            ? "f8699e40-5b4d-11cf-a8fd-00805f5c442b"
            : "bc19efc0-5b4d-11cf-a8fd-00805f5c442b");
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(streamPropertiesOffset + 64), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(streamPropertiesOffset + 72), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(streamPropertiesOffset + 78), 0x0161);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(streamPropertiesOffset + 80), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(streamPropertiesOffset + 82), 32000);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(streamPropertiesOffset + 86), 12000);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(streamPropertiesOffset + 90), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(streamPropertiesOffset + 92), 16);
        WriteGuid(data, headerSize, "75b22636-668e-11cf-a6d9-00aa0062ce6c");
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(headerSize + 16), dataSize);
        fileId.CopyTo(data, headerSize + 24);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(headerSize + 40), 2);
        data[headerSize + 48] = 1;
        data[headerSize + 49] = 1;
        "packets!"u8.CopyTo(data.AsSpan(headerSize + 50));
        for (var index = headerSize + dataSize; index < data.Length; index++)
        {
            data[index] = (byte)(index % 251);
        }
        return data;
    }

    /// <summary>Writes a literal ASF identifier using the container's standard GUID byte representation.</summary>
    /// <param name="data">The independent fixture buffer.</param>
    /// <param name="offset">The declared identifier location.</param>
    /// <param name="identifier">The literal format identifier.</param>
    private static void WriteGuid(byte[] data, int offset, string identifier) =>
        new Guid(identifier).ToByteArray().CopyTo(data, offset);
}
