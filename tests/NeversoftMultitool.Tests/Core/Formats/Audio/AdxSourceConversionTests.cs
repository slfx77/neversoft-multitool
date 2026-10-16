using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks complete ADX input admission, original cursor retirement and unchanged PCM output.</summary>
public sealed class AdxSourceConversionTests
{
    /// <summary>Nonphysical and renamed forward-only inputs produce the byte decoder's exact WAV after one bounded drain.</summary>
    /// <param name="renamed">Whether the source exposes an original physical name with a different planned output stem.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteForwardSourceUsesBoundedReadsAndPreservesWav(bool renamed)
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = CreateAdx(tail: 65_573);
        var expectedDirectory = Path.Combine(output.Path, "expected");
        var expected = AdxDecoder.ConvertToWav(bytes, "planned", expectedDirectory);
        Assert.True(expected.Success, expected.ErrorMessage);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 997, seekable: false);
        using var source = new WavePassThroughTestSource("original.adx", () => cursor,
            renamed ? Path.Combine(output.Path, "original.adx") : null);

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "original.adx", "ADX", output.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(expected.SamplesWritten, result.SamplesWritten);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(expectedDirectory, "planned.wav"),
                TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(Path.Combine(output.Path, "planned.wav"),
                TestContext.Current.CancellationToken));
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Complete capture uses the original cursor's remainder and retires it before exposing the snapshot.</summary>
    [Fact]
    public void PositionedCaptureClosesOriginalBeforeDecoderAdmission()
    {
        var bytes = CreateAdx();
        const int origin = 13;
        var positioned = new byte[origin + bytes.Length];
        bytes.CopyTo(positioned, origin);
        using var cursor = new BinkProbeTestStream(positioned, positioned.Length) { Position = origin };
        using var source = new WavePassThroughTestSource("positioned.adx", () => cursor);

        using var snapshot = AudioSourceInput.PrepareSnapshot(source, TestContext.Current.CancellationToken);

        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.Equal(bytes.Length, snapshot.Length);
        var captured = new byte[bytes.Length];
        snapshot.Stream.ReadExactly(captured);
        Assert.Equal(bytes, captured);
        Assert.False(source.Disposed);
    }

    /// <summary>Prepared bytes and original same-stem physical files keep their existing routes and do not open the source.</summary>
    /// <param name="prepared">Whether the caller supplies the original payload rather than the physical path route.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingPreparedAndPhysicalRoutesRemainUnchanged(bool prepared)
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = CreateAdx();
        var path = Path.Combine(output.Path, "original.adx");
        await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);
        using var source = new WavePassThroughTestSource("original.adx",
            () => throw new InvalidOperationException("Existing route must not open the asset cursor."), path);
        var stem = prepared ? "planned" : "original";
        var request = new AudioConversionRequest(source, "original.adx", "ADX", output.Path, stem)
        {
            Payload = prepared ? bytes : null
        };

        var result = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(108, new FileInfo(Path.Combine(output.Path, stem + ".wav")).Length);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A fully read truncated ADX retains its exact codec error and creates no output.</summary>
    [Fact]
    public async Task TruncatedDeclaredFrameKeepsExistingCodecResult()
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = CreateAdx(complete: false);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, seekable: false);
        using var source = new WavePassThroughTestSource("truncated.adx", () => cursor);

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "truncated.adx", "ADX", output.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal("ADX payload is truncated: header declares 32 samples per channel " +
            "requiring 18 bytes, but only 0 bytes are available.", result.ErrorMessage);
        Assert.True(cursor.Closed);
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>A later source failure precedes invalid-header classification; a simultaneous close failure remains primary.</summary>
    /// <param name="closeFails">Whether original cursor retirement also raises its exact failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteInputFailurePrecedesCodecAndPreservesClosePriority(bool closeFails)
    {
        using var output = new AudioConversionTestDirectory();
        var readFailure = new IOException("Original encoded source read failed.");
        var closeFailure = new IOException("Original encoded cursor close failed.");
        using var cursor = new BinkProbeTestStream(new byte[18], 80, maximumRead: 18, seekable: false)
        {
            FailAfterBytes = 18,
            ReadFailure = readFailure,
            CloseFailure = closeFails ? closeFailure : null
        };
        using var source = new WavePassThroughTestSource("invalid.adx", () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "invalid.adx", "ADX", output.Path, "planned"),
            TestContext.Current.CancellationToken));

        Assert.Same(closeFails ? closeFailure : readFailure, actual);
        if (closeFails)
        {
            Assert.Same(readFailure, actual.Data["AudioSourceInput.InputPreparationFailure"]);
            Assert.Same(cursor, actual.Data["AudioSourceInput.InputRetirement"]);
        }

        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.False(source.Disposed);
    }

    /// <summary>A close failure after complete valid input prevents any codec output from being published.</summary>
    [Fact]
    public async Task SourceCloseFailurePreventsWavCreation()
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = CreateAdx();
        var closeFailure = new IOException("Encoded input could not retire.");
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length) { CloseFailure = closeFailure };
        using var source = new WavePassThroughTestSource("complete.adx", () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "complete.adx", "ADX", output.Path, "planned"),
            TestContext.Current.CancellationToken));

        Assert.Same(closeFailure, actual);
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.False(source.Disposed);
    }

    /// <summary>Canceling complete input drain preserves the job token, closes the cursor and creates no WAV.</summary>
    [Fact]
    public async Task CaptureCancellationRetainsExactTokenAndNoOutput()
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        var bytes = CreateAdx(tail: 65_573);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 4096, seekable: false);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead >= 64 * 1024)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("cancel.adx", () => cursor);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AudioConversionOperation().ExecuteAsync(
                new AudioConversionRequest(source, "cancel.adx", "ADX", output.Path, "planned"),
                cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.True(cursor.BytesRead < bytes.Length);
        Assert.Empty(Directory.GetFiles(output.Path));
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation during actual ADX frame decoding preserves the token and leaves the prepared cursor borrowed.</summary>
    [Fact]
    public void FrameCancellationRetainsExactTokenAndBorrowedCursor()
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        var bytes = CreateAdx(frames: 2);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead > 18)
            {
                cancellation.Cancel();
            }
        };

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            AdxDecoder.ConvertPreparedToWav(cursor, "planned", output.Path, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.CanRead);
        Assert.Equal(0, cursor.DisposeCount);
        Assert.Empty(Directory.GetFiles(output.Path));
    }

    /// <summary>Actual registered ADX operations preserve nonzero channel histories and clip the final block exactly.</summary>
    /// <param name="route">Physical, source-captured or explicitly prepared conversion ownership.</param>
    /// <param name="channels">The source channel count, including an accepted count above stereo.</param>
    /// <returns>Completion after independent exact PCM, route and source-lifetime assertions.</returns>
    [Theory]
    [InlineData("source", 1)]
    [InlineData("source", 2)]
    [InlineData("source", 3)]
    [InlineData("physical", 2)]
    [InlineData("physical", 3)]
    [InlineData("prepared", 2)]
    [InlineData("prepared", 3)]
    public async Task ActualOperationPreservesNonzeroChannelsAndPartialFinalBlock(string route, int channels)
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = CreateNonzeroAdx(channels, tail: 17);
        var unchanged = bytes.ToArray();
        var inputPath = Path.Combine(output.Path, "original.adx");
        if (route == "physical")
        {
            await File.WriteAllBytesAsync(inputPath, bytes, TestContext.Current.CancellationToken);
        }
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length, maximumRead: 13, seekable: false);
        var physicalPath = route == "source" ? null : inputPath;
        using var source = new WavePassThroughTestSource("original.adx", () =>
            route == "source" ? cursor : throw new InvalidOperationException("This route must not open the asset cursor."),
            physicalPath);
        var stem = route == "physical" ? "original" : "planned";
        var request = new AudioConversionRequest(source, source.EntryName, "ADX", output.Path, stem)
        {
            Payload = route == "prepared" ? bytes : null
        };

        var result = await ApplicationOperations.Create().ExecuteAsync<AudioConversionRequest, AudioConvertResult>(
            "audio.convert.adx", request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(1, result.SamplesWritten);
        AssertNonzeroAdxWave(Path.Combine(output.Path, stem + ".wav"), channels);
        Assert.Equal(unchanged, bytes);
        Assert.Equal(route == "source" ? 1 : 0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        if (route == "source")
        {
            Assert.True(cursor.Closed);
            Assert.Equal(bytes.Length, cursor.BytesRead);
            Assert.Equal(1, cursor.DisposeCount);
            Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        }
        if (route == "physical")
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(inputPath, TestContext.Current.CancellationToken));
        }
        Assert.Equal(route == "physical" ? 2 : 1, Directory.GetFiles(output.Path).Length);
    }

    /// <summary>Production physical and prepared helper paths preserve existing output when payload delivery is canceled.</summary>
    /// <param name="physical">Whether the physical ownership helper opens and retires the injected exact source cursor.</param>
    /// <returns>Completion after original-token cancellation and removal of the incomplete sibling stage.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PayloadCancellationPreservesExistingDestinationAndExactToken(bool physical)
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = CreateNonzeroAdx(2);
        var inputPath = Path.Combine(output.Path, "original.adx");
        await File.WriteAllBytesAsync(inputPath, bytes, TestContext.Current.CancellationToken);
        var destination = Path.Combine(output.Path, "original.wav");
        byte[] previous = [1, 7, 9, 4];
        await File.WriteAllBytesAsync(destination, previous, TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead > 18 + 18)
            {
                cancellation.Cancel();
            }
        };
        var opens = 0;

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            if (physical)
            {
                AdxDecoder.ConvertPhysicalToWav(inputPath, output.Path, cancellation.Token, path =>
                {
                    Assert.Equal(inputPath, path);
                    opens++;
                    return cursor;
                });
            }
            else
            {
                AdxDecoder.ConvertPreparedToWav(cursor, "original", output.Path, cancellation.Token);
            }
        });

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.BytesRead > 18);
        Assert.Equal(previous, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(inputPath, TestContext.Current.CancellationToken));
        Assert.Equal(2, Directory.GetFiles(output.Path).Length);
        Assert.Equal(physical ? 1 : 0, opens);
        Assert.Equal(physical, cursor.Closed);
        Assert.Equal(physical ? 1 : 0, cursor.DisposeCount);
    }

    /// <summary>An ordinary prepared-input read failure preserves the prior destination while keeping the borrowed cursor open.</summary>
    /// <returns>Completion after the existing error result and sibling-stage cleanup assertions.</returns>
    [Fact]
    public async Task PreparedPayloadFailurePreservesExistingOutputAndBorrowedCursor()
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = CreateNonzeroAdx(2);
        var readFailure = new IOException("Prepared ADX payload read failed.");
        using var cursor = new BinkProbeTestStream(bytes, bytes.Length)
        {
            ReadFailure = readFailure, FailAfterBytes = 18 + 18
        };
        var destination = Path.Combine(output.Path, "planned.wav");
        byte[] previous = [8, 6, 7, 5, 3, 0, 9];
        await File.WriteAllBytesAsync(destination, previous, TestContext.Current.CancellationToken);

        var result = AdxDecoder.ConvertPreparedToWav(cursor, "planned", output.Path, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal(readFailure.Message, result.ErrorMessage);
        Assert.Equal(previous, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(output.Path)));
        Assert.True(cursor.CanRead);
        Assert.Equal(0, cursor.DisposeCount);
        Assert.True(cursor.ReadFailureRaised);
    }

    /// <summary>Actual physical and prepared operations refuse to replace a known source carrying ADX under a WAV filename.</summary>
    /// <param name="prepared">Whether explicit bytes retain precedence while the known source path remains protected.</param>
    /// <returns>Completion after original bytes, zero asset openings and no partial-stage assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualKnownPathOperationRejectsSourceAliasBeforePublication(bool prepared)
    {
        using var output = new AudioConversionTestDirectory();
        var bytes = CreateNonzeroAdx(2);
        var inputPath = Path.Combine(output.Path, "original.wav");
        await File.WriteAllBytesAsync(inputPath, bytes, TestContext.Current.CancellationToken);
        using var source = new WavePassThroughTestSource("original.wav", () =>
            throw new InvalidOperationException("Physical conversion must not open the asset cursor."), inputPath);

        var request = new AudioConversionRequest(source, source.EntryName, "ADX", output.Path, "original")
        {
            Payload = prepared ? bytes : null
        };
        var result = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.Equal("output path aliases, or is byte-identical to, a protected source file", result.ErrorMessage);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(inputPath, TestContext.Current.CancellationToken));
        Assert.Equal(inputPath, Assert.Single(Directory.GetFiles(output.Path)));
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Builds two nonzero ADX block groups with a three-sample final group and independent channel histories.</summary>
    /// <param name="channels">The original one-to-three-channel count.</param>
    /// <param name="tail">Unused bytes that source capture must still admit completely.</param>
    /// <returns>Complete ADX bytes whose zero-highpass coefficients produce independently calculable integer ramps.</returns>
    private static byte[] CreateNonzeroAdx(int channels, int tail = 0)
    {
        const int samples = 35;
        const int blockBytes = 18;
        const int blockGroups = 2;
        var bytes = new byte[18 + blockGroups * channels * blockBytes + tail];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, 0x8000);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 14);
        bytes[4] = 3;
        bytes[5] = blockBytes;
        bytes[6] = 4;
        bytes[7] = (byte)channels;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 44_100);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), samples);
        for (var group = 0; group < blockGroups; group++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                var offset = 18 + (group * channels + channel) * blockBytes;
                var scale = channel == 1 ? (short)1 : (short)0;
                BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(offset), scale);
                var packed = channel switch { 0 => (byte)0x11, 1 => (byte)0xFF, _ => (byte)0x22 };
                bytes.AsSpan(offset + 2, blockBytes - 2).Fill(packed);
            }
        }
        return bytes;
    }

    /// <summary>Checks exact source-derived PCM ramps independently of the ADX decoder and clips at the authored sample count.</summary>
    /// <param name="path">The actual output produced by the operation.</param>
    /// <param name="channels">The original one-to-three-channel order.</param>
    private static void AssertNonzeroAdxWave(string path, int channels)
    {
        const int samples = 35;
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(44 + samples * channels * sizeof(short), bytes.Length);
        Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22)));
        Assert.Equal(44_100, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24)));
        for (var frame = 0; frame < samples; frame++)
        {
            var triangular = (frame + 1) * (frame + 2) / 2;
            for (var channel = 0; channel < channels; channel++)
            {
                var factor = channel switch { 0 => 1, 1 => -2, _ => 2 };
                var expected = (short)(factor * triangular);
                var offset = 44 + (frame * channels + channel) * sizeof(short);
                Assert.Equal(expected, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset)));
            }
        }
    }

    /// <summary>Constructs complete zero-valued ADX blocks and optional trailing encoded bytes independently of the parser.</summary>
    /// <param name="complete">Whether the declared frame blocks are physically present.</param>
    /// <param name="frames">The declared number of mono blocks, each carrying 32 samples.</param>
    /// <param name="tail">Unused trailing bytes which still must finish input admission.</param>
    /// <returns>The small independently authored ADX fixture.</returns>
    private static byte[] CreateAdx(bool complete = true, int frames = 1, int tail = 0)
    {
        var bytes = new byte[18 + (complete ? frames * 18 : 0) + tail];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, 0x8000);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 14);
        bytes[4] = 3;
        bytes[5] = 18;
        bytes[6] = 4;
        bytes[7] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 44_100);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), (uint)(frames * 32));
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16), 500);
        return bytes;
    }
}
