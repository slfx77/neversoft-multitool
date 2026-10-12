using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies exact block-based Xbox PCM conversion, bounded source access and existing operation contracts.</summary>
public sealed class XboxPcmSourceConversionTests
{
    /// <summary>Zero nibbles at step index zero preserve each independently seeded channel through complete blocks.</summary>
    /// <param name="channels">Mono or stereo block layout.</param>
    /// <param name="forwardOnly">Whether source preparation must create a bounded seekable snapshot.</param>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void SourcePreservesChannelSamplesAndIgnoresIncompleteTail(int channels, bool forwardOnly)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new XboxPcmBlockTestStream(3, channels, seekable: !forwardOnly, tailBytes: 17);
        using var source = new WavePassThroughTestSource("original.pcm", () => cursor);

        var result = XboxPcmDecoder.ConvertSourceToWav(source, "renamed", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        AssertKnownSamples(Path.Combine(directory.Path, "renamed.wav"), channels, 3);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
        Assert.Single(Directory.EnumerateFiles(directory.Path));
    }

    /// <summary>The real extent controls admission and corrupt chunks after the declared data never become a second payload.</summary>
    /// <param name="overstatedData">Whether the declared data extent also exceeds the actual remaining bytes.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceIgnoresUnreliableRiffSizeAndTrailingGarbage(bool overstatedData)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new XboxPcmBlockTestStream(2, trailingBytes: [0x62, 0x61, 0x64, 0x21, 0xFF, 0xFF, 0xFF, 0xFF]);
        BinaryPrimitives.WriteUInt32LittleEndian(cursor.Header.AsSpan(4), uint.MaxValue);
        if (overstatedData)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(cursor.Header.AsSpan(44), uint.MaxValue);
        }
        using var source = new WavePassThroughTestSource("irregular.pcm", () => cursor);

        var result = XboxPcmDecoder.ConvertSourceToWav(source, "bounded", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        AssertKnownSamples(Path.Combine(directory.Path, "bounded.wav"), 1, 2);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Malformed or unsupported headers retain their existing ordinary diagnostics without publishing output.</summary>
    /// <param name="field">The deliberately corrupted field or absent complete-block case.</param>
    /// <param name="message">The existing diagnostic fragment.</param>
    [Theory]
    [InlineData("magic", "Not a RIFF/WAVE container")]
    [InlineData("format", "Unexpected wFormatTag 0x0001")]
    [InlineData("channels", "Unsupported channel count 3")]
    [InlineData("alignment", "Unexpected nBlockAlign 35")]
    [InlineData("rate", "Invalid sample rate 0")]
    [InlineData("partial", "No complete ADPCM blocks")]
    public void SourceRejectsInvalidAdmissionWithoutPublication(string field, string message)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new XboxPcmBlockTestStream(field == "partial" ? 0 : 1, tailBytes: 7);
        switch (field)
        {
            case "magic": cursor.Header[0] = 0; break;
            case "format": BinaryPrimitives.WriteUInt16LittleEndian(cursor.Header.AsSpan(20), 1); break;
            case "channels": BinaryPrimitives.WriteUInt16LittleEndian(cursor.Header.AsSpan(22), 3); break;
            case "alignment": BinaryPrimitives.WriteUInt16LittleEndian(cursor.Header.AsSpan(32), 35); break;
            case "rate": BinaryPrimitives.WriteInt32LittleEndian(cursor.Header.AsSpan(24), 0); break;
        }
        using var source = new WavePassThroughTestSource("rejected.pcm", () => cursor);

        var result = XboxPcmDecoder.ConvertSourceToWav(source, "rejected", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains(message, result.ErrorMessage);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
    }

    /// <summary>A bad block beyond several bounded chunks reports its original ordinal and preserves the prior destination.</summary>
    [Fact]
    public void InvalidLaterBlockRetainsAbsoluteDiagnosticAndPriorOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "converted.wav");
        var original = "previous complete WAV"u8.ToArray();
        File.WriteAllBytes(destination, original);
        using var cursor = new XboxPcmBlockTestStream(4100, 2, maximumReadBytes: 4096)
        {
            InvalidBlock = 4097,
            InvalidChannel = 1
        };
        using var source = new WavePassThroughTestSource("bad-block.pcm", () => cursor);

        var result = XboxPcmDecoder.ConvertSourceToWav(source, "converted", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("Xbox ADPCM block 4097, channel 1 has invalid initial step index 89 (expected 0..88)", result.ErrorMessage);
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>A generated large source produces the exact frame extent using bounded reads and no original byte materialization.</summary>
    [Fact]
    public void LargeVirtualSourceUsesBoundedReadsAndExactFrameExtent()
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new XboxPcmBlockTestStream(10000, 2, maximumReadBytes: 4096);
        using var source = new WavePassThroughTestSource("large.pcm", () => cursor);

        var result = XboxPcmDecoder.ConvertSourceToWav(source, "large", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var path = Path.Combine(directory.Path, "large.wav");
        AssertWaveHeader(path, 2, 10000);
        using var output = File.OpenRead(path);
        AssertSampleAt(output, 0, 1000);
        AssertSampleAt(output, 1, -2000);
        AssertSampleAt(output, 10000L * 64 * 2 - 2, 2999);
        AssertSampleAt(output, 10000L * 64 * 2 - 1, -1);
        Assert.InRange(cursor.MaximumRequestedBytes, 1, 65536);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
    }

    /// <summary>The retained PCM byte limit rejects a virtual oversized decode before reading a body or creating output.</summary>
    [Fact]
    public void OversizedDecodedExtentRejectsBeforeBodyOrPublication()
    {
        using var directory = new AudioConversionTestDirectory();
        var blocks = Array.MaxLength / 128 + 1;
        using var cursor = new XboxPcmBlockTestStream(blocks) { RejectBodyReads = true };
        using var source = new WavePassThroughTestSource("oversized.pcm", () => cursor);

        var result = XboxPcmDecoder.ConvertSourceToWav(source, "oversized", directory.Path,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("runtime byte-array limit", result.ErrorMessage);
        Assert.Equal(0, cursor.BodyReadAttempts);
        Assert.Equal(0, source.Reads);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.True(cursor.Closed);
    }

    /// <summary>Original input failure or cancellation remains authoritative after partial decoding and preserves prior output.</summary>
    /// <param name="cancel">Whether the controlled interruption cancels instead of throwing the original I/O error.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InterruptedSourcePreservesFailureTokenAndDestination(bool cancel)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var destination = Path.Combine(directory.Path, "converted.wav");
        var original = "previous complete WAV"u8.ToArray();
        File.WriteAllBytes(destination, original);
        var failure = new IOException("Original Xbox PCM source read failed.");
        XboxPcmBlockTestStream? cursor = null;
        cursor = new XboxPcmBlockTestStream(4000, maximumReadBytes: 4096)
        {
            AfterRead = () =>
            {
                if (cursor is not { BytesRead: > 4096 })
                {
                    return;
                }
                if (cancel)
                {
                    cancellation.Cancel();
                }
                else
                {
                    throw failure;
                }
            }
        };
        using var ownedCursor = cursor;
        using var source = new WavePassThroughTestSource("interrupted.pcm", () => cursor);

        var actual = Assert.ThrowsAny<Exception>(() =>
        {
            _ = XboxPcmDecoder.ConvertSourceToWav(source, "converted", directory.Path, cancellation.Token);
        });

        if (cancel)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(actual).CancellationToken);
        }
        else
        {
            Assert.Same(failure, actual);
        }
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path));
        Assert.True(cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A source-close failure retains the successful published WAV and exact cursor for explicit retry.</summary>
    /// <returns>Completion after the original close failure is retried through the existing retirement owner.</returns>
    [Fact]
    public async Task FailedSourceCloseRetainsSuccessfulOutputAndRetry()
    {
        using var directory = new AudioConversionTestDirectory();
        var failure = new IOException("Original PCM cursor cannot yet close.");
        using var cursor = new XboxPcmBlockTestStream(1) { CloseFailure = failure, CloseFailuresRemaining = 1 };
        using var source = new WavePassThroughTestSource("owned.pcm", () => cursor);

        var actual = Assert.Throws<IOException>(() =>
        {
            _ = XboxPcmDecoder.ConvertSourceToWav(source, "owned", directory.Path, TestContext.Current.CancellationToken);
        });

        Assert.Same(failure, actual);
        Assert.True(Assert.IsType<AudioConvertResult>(actual.Data["AudioSourceInput.OperationResult"]).Success);
        AssertKnownSamples(Path.Combine(directory.Path, "owned.wav"), 1, 1);
        Assert.False(cursor.Closed);
        var retirement = AudioSourceInput.GetRetirement(actual);
        Assert.NotNull(retirement);
        await retirement.DisposeAsync();
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>The synchronous dispatcher and asynchronous handler stream renamed or physical-hinted original sources.</summary>
    /// <param name="asynchronous">Whether the asynchronous operation entry point is exercised.</param>
    /// <param name="physical">Whether a physical hint must not replace the original supplied source cursor.</param>
    /// <param name="stem">The original or explicitly renamed output stem.</param>
    /// <returns>Completion after exact samples and source-access checks.</returns>
    [Theory]
    [InlineData(false, false, "renamed")]
    [InlineData(false, true, "original")]
    [InlineData(true, true, "renamed")]
    public async Task SourceDispatchPreservesPhysicalAndRenamedInputs(bool asynchronous, bool physical, string stem)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cursor = new XboxPcmBlockTestStream(2, 2);
        using var source = new WavePassThroughTestSource("original.pcm", () => cursor,
            physical ? Path.Combine(directory.Path, "absent", "original.pcm") : null);
        var request = new AudioConversionRequest(source, source.EntryName, "PCM", directory.Path, stem);
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Success, result.ErrorMessage);
        AssertKnownSamples(Path.Combine(directory.Path, stem + ".wav"), 2, 2);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Explicit bytes win over both an unavailable physical hint and a forbidden original cursor.</summary>
    /// <param name="asynchronous">Whether the asynchronous handler or synchronous dispatcher is exercised.</param>
    /// <returns>Completion after exact output, unchanged payload and zero source-access checks.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedPayloadWinsOverUnavailableSource(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        using var encoded = new XboxPcmBlockTestStream(1);
        using var buffer = new MemoryStream();
        await encoded.CopyToAsync(buffer, TestContext.Current.CancellationToken);
        var payload = buffer.ToArray();
        var original = payload.ToArray();
        using var source = new WavePassThroughTestSource("original.pcm",
            () => throw new InvalidOperationException("Prepared PCM must not open its original source."),
            Path.Combine(directory.Path, "absent", "original.pcm"));
        var request = new AudioConversionRequest(source, source.EntryName, "PCM", directory.Path, "prepared")
        {
            Payload = payload
        };
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Success, result.ErrorMessage);
        AssertKnownSamples(Path.Combine(directory.Path, "prepared.wav"), 1, 1);
        Assert.Equal(original, payload);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Checks every independently seeded sample in a small converted fixture.</summary>
    /// <param name="path">The actual published PCM16 WAV.</param>
    /// <param name="channels">The independently authored channel count.</param>
    /// <param name="blocks">The number of complete encoded blocks.</param>
    private static void AssertKnownSamples(string path, int channels, int blocks)
    {
        AssertWaveHeader(path, channels, blocks);
        using var output = File.OpenRead(path);
        for (var block = 0; block < blocks; block++)
        {
            for (var frame = 0; frame < 64; frame++)
            {
                for (var channel = 0; channel < channels; channel++)
                {
                    var expected = (short)((channel == 0 ? 1000 : -2000) + block % 2000);
                    AssertSampleAt(output, ((long)block * 64 + frame) * channels + channel, expected);
                }
            }
        }
    }

    /// <summary>Checks concrete RIFF fields and exact decoded frame extent without buffering the WAV payload.</summary>
    /// <param name="path">The actual published WAV.</param>
    /// <param name="channels">The independently authored channels.</param>
    /// <param name="blocks">The complete source blocks, each emitting 64 frames.</param>
    private static void AssertWaveHeader(string path, int channels, int blocks)
    {
        using var output = File.OpenRead(path);
        Span<byte> header = stackalloc byte[44];
        output.ReadExactly(header);
        var dataLength = (long)blocks * 64 * channels * 2;
        Assert.Equal(44 + dataLength, output.Length);
        Assert.True(header[..4].SequenceEqual("RIFF"u8));
        Assert.True(header[8..12].SequenceEqual("WAVE"u8));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(header[20..]));
        Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(header[22..]));
        Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(header[24..]));
        Assert.Equal(dataLength, BinaryPrimitives.ReadUInt32LittleEndian(header[40..]));
    }

    /// <summary>Checks one independently expected signed sample using a fixed two-byte read.</summary>
    /// <param name="output">Borrowed published-WAV cursor.</param>
    /// <param name="sampleIndex">Interleaved sample index from the beginning of PCM data.</param>
    /// <param name="expected">The independently authored predictor retained by zero nibbles.</param>
    private static void AssertSampleAt(Stream output, long sampleIndex, short expected)
    {
        output.Position = 44 + sampleIndex * 2;
        Span<byte> bytes = stackalloc byte[2];
        output.ReadExactly(bytes);
        Assert.Equal(expected, BinaryPrimitives.ReadInt16LittleEndian(bytes));
    }
}
