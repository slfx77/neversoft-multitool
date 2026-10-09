using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks ordinary WAV source admission and metadata without permitting whole-payload source reads.</summary>
public sealed class StandardWaveSourceProbeTests
{
    /// <summary>A fragmented forward-only cursor produces duration after complete suffix admission.</summary>
    [Fact]
    public async Task FragmentedSourceReportsDurationAndClosesOnlyOpenedCursor()
    {
        var wave = WavePassThroughTestData.Build();
        var original = wave.ToArray();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false),
            maximumRead: 3, exposeLength: false);
        using var source = new WavePassThroughTestSource("metadata.wav", () => cursor);

        var result = await StandardAudioFormatSupport.ProbeWaveAsync(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(8d / 16000, result.Value.DurationSeconds);
        Assert.Equal(wave.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 65536);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
        Assert.Equal(original, wave);
    }

    /// <summary>A genuinely seekable borrowed-memory cursor is independently closed while its source and bytes survive.</summary>
    [Fact]
    public async Task SeekableSourceClosesOnlyOpenedCursor()
    {
        var wave = WavePassThroughTestData.Build();
        var original = wave.ToArray();
        using var cursor = new BorrowedMemoryReadStream(wave);
        using var source = new WavePassThroughTestSource("seekable.wav", () => cursor);

        var result = await StandardAudioFormatSupport.ProbeWaveAsync(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(8d / 16000, result.Value.DurationSeconds);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(cursor.CanRead);
        Assert.False(source.Disposed);
        Assert.Equal(original, wave);
    }

    /// <summary>Admitted WAVE with a zero or signed-negative average byte rate retains unknown duration.</summary>
    /// <param name="byteRate">The unsigned header bits whose legacy signed interpretation is not positive.</param>
    [Theory]
    [InlineData(0U)]
    [InlineData(0x80000000U)]
    [InlineData(uint.MaxValue)]
    public async Task NonpositiveSignedByteRateDoesNotRejectContainerOrInventDuration(uint byteRate)
    {
        var wave = WavePassThroughTestData.Build();
        BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset + 8), byteRate);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("unknown-duration.wav", () => cursor);

        var result = await StandardAudioFormatSupport.ProbeWaveAsync(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Null(result.Value.DurationSeconds);
        Assert.Equal(wave.Length, cursor.BytesRead);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>The ordinary gate retains positive unknown/extensible tags and zero bit depth without claiming decoding.</summary>
    /// <param name="formatTag">An originally admitted tag that a strict PCM-only metadata reader would reject.</param>
    [Theory]
    [InlineData(0x1337)]
    [InlineData(0xFFFF)]
    public async Task PositiveNonPcmTagsRetainLegacyAdmission(int formatTag)
    {
        var wave = WavePassThroughTestData.Build();
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset), (ushort)formatTag);
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset + 14), 0);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("opaque-format.wav", () => cursor);

        var result = await StandardAudioFormatSupport.ProbeWaveAsync(source, TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(8d / 16000, result.Value.DurationSeconds);
        Assert.Equal(wave.Length, cursor.BytesRead);
        Assert.True(cursor.Closed);
    }

    /// <summary>The last complete fmt before first data controls admission and duration, regardless of earlier fields.</summary>
    /// <param name="lastIsValid">Whether the second format repairs an earlier invalid tag or invalidates a valid one.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LastFormatBeforeDataControlsAdmissionAndByteRate(bool lastIsValid)
    {
        var wave = WavePassThroughTestData.Build();
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset),
            lastIsValid ? (ushort)0 : (ushort)1);
        wave = InsertLastFormat(wave, lastIsValid ? (ushort)1 : (ushort)0, 8000);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("duplicate-format.wav", () => cursor);

        var result = await StandardAudioFormatSupport.ProbeWaveAsync(source, TestContext.Current.CancellationToken);

        if (lastIsValid)
        {
            Assert.NotNull(result);
            Assert.Equal(8d / 8000, result.Value.DurationSeconds);
            Assert.Equal(wave.Length, cursor.BytesRead);
        }
        else
        {
            Assert.Null(result);
        }

        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Actual data truncation and a RIFF extent ending before data are unsupported, with cursor retirement.</summary>
    /// <param name="truncateData">Whether actual bytes are missing instead of the enclosing RIFF bound being too small.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MalformedOrTruncatedSourceReturnsNull(bool truncateData)
    {
        var wave = WavePassThroughTestData.Build();
        if (truncateData)
        {
            wave = wave[..(WavePassThroughTestData.DataOffset + 1)];
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(4), 4);
        }

        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("malformed.wav", () => cursor);

        Assert.Null(await StandardAudioFormatSupport.ProbeWaveAsync(source, TestContext.Current.CancellationToken));

        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Opening or late opaque-suffix read failures remain the original I/O exception, not malformed metadata.</summary>
    /// <param name="failOpening">Whether the failure occurs before the owned cursor is returned.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SourceIoFailuresPropagateOriginalIdentity(bool failOpening)
    {
        var wave = WavePassThroughTestData.Build();
        var failure = new IOException("Independent WAV metadata source failure.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false), exposeLength: false)
        {
            ReadFailure = failure,
            FailAfterBytes = wave.Length - 8
        };
        using var source = new WavePassThroughTestSource("unreadable.wav", () => failOpening ? throw failure : cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            StandardAudioFormatSupport.ProbeWaveAsync(source, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(!failOpening, cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation remains cancellation before opening and during the payload, without retiring the source owner.</summary>
    /// <param name="cancelBeforeOpen">Whether no cursor should be requested.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationRetainsOriginalTokenAndCursorBoundary(bool cancelBeforeOpen)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(WavePassThroughTestData.Build(4096), false),
            exposeLength: false)
        {
            AfterRead = count =>
            {
                if (count >= 200)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("cancel.wav", () => cursor);
        if (cancelBeforeOpen)
        {
            await cancellation.CancelAsync();
        }

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StandardAudioFormatSupport.ProbeWaveAsync(source, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(cancelBeforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(!cancelBeforeOpen, cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The unchanged public path API retains the WAV label, content gate and exact malformed reason.</summary>
    /// <param name="valid">Whether the independent fixture retains a positive format tag.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublicPathProbePreservesSupportAndMalformedReason(bool valid)
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "metadata.WaV");
        var wave = WavePassThroughTestData.Build();
        if (!valid)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset), 0);
        }

        await File.WriteAllBytesAsync(path, wave, TestContext.Current.CancellationToken);

        var result = FormatProbe.ProbeAudio(path);

        Assert.Equal("WAV Audio", result.FormatName);
        Assert.Equal(valid ? FormatProbe.FormatSupport.Supported : FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal(valid ? null : "Not a complete, playable RIFF/WAVE file", result.UnsupportedReason);
        Assert.Equal(wave, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(wave.Length, exclusive.Length);
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    /// <summary>A scanner receives completed metadata even when an admitted container has no known duration.</summary>
    /// <param name="knownDuration">Whether the signed average byte rate permits computing a duration.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScannerSourceProbeReturnsCompletedMetadata(bool knownDuration)
    {
        var wave = WavePassThroughTestData.Build();
        if (!knownDuration)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset + 8),
                0x80000000U);
        }

        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("scanner.wav", () => cursor);

        var result = FormatProbeAudio.ProbeStandardWaveSource(source, out var metadata,
            TestContext.Current.CancellationToken);

        Assert.Equal(FormatProbe.FormatSupport.Supported, result.Support);
        Assert.Equal("WAV Audio", result.FormatName);
        Assert.Null(result.UnsupportedReason);
        Assert.NotNull(metadata);
        Assert.Equal(knownDuration ? 8d / 16000 : (double?)null, metadata.Value.DurationSeconds);
        Assert.Equal(wave.Length, cursor.BytesRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Malformed scanner input keeps the established reason and publishes no completed metadata.</summary>
    [Fact]
    public void ScannerSourceProbeRetainsMalformedReason()
    {
        var wave = WavePassThroughTestData.Build();
        BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset), 0);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("malformed-scanner.wav", () => cursor);

        var result = FormatProbeAudio.ProbeStandardWaveSource(source, out var metadata,
            TestContext.Current.CancellationToken);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("WAV Audio", result.FormatName);
        Assert.Equal("Not a complete, playable RIFF/WAVE file", result.UnsupportedReason);
        Assert.Null(metadata);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>The scanner translates opening or read I/O faults to the original diagnostic without retaining a cursor.</summary>
    /// <param name="failOpening">Whether the fault occurs before any cursor was returned.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScannerSourceProbeRetainsIoDiagnostic(bool failOpening)
    {
        var failure = new IOException("Original scanner source diagnostic.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(WavePassThroughTestData.Build(), false),
            exposeLength: false)
        {
            ReadFailure = failure,
            FailAfterBytes = 40
        };
        using var source = new WavePassThroughTestSource("unreadable-scanner.wav",
            () => failOpening ? throw failure : cursor);

        var result = FormatProbeAudio.ProbeStandardWaveSource(source, out var metadata,
            TestContext.Current.CancellationToken);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("WAV Audio", result.FormatName);
        Assert.Equal(failure.Message, result.UnsupportedReason);
        Assert.Null(metadata);
        Assert.Equal(!failOpening, cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The scanner does not turn cancellation into an unsupported result or dispose the borrowed source.</summary>
    /// <param name="cancelBeforeOpen">Whether cancellation prevents cursor admission entirely.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScannerSourceProbePropagatesCancellation(bool cancelBeforeOpen)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(WavePassThroughTestData.Build(), false),
            exposeLength: false)
        {
            AfterRead = count =>
            {
                if (count >= 40)
                {
                    cancellation.Cancel();
                }
            }
        };
        using var source = new WavePassThroughTestSource("canceled-scanner.wav", () => cursor);
        if (cancelBeforeOpen)
        {
            cancellation.Cancel();
        }

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
            FormatProbeAudio.ProbeStandardWaveSource(source, out _, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(cancelBeforeOpen ? 0 : 1, source.Opens);
        Assert.Equal(!cancelBeforeOpen, cursor.Closed);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>A borrowed memory window excludes surrounding carrier bytes while retaining legacy duration and input bytes.</summary>
    [Fact]
    public void MemoryWindowUsesOnlySuppliedContainer()
    {
        var wave = WavePassThroughTestData.Build();
        byte[] carrier = [91, 92, 93, .. wave, 94, 95];
        var original = carrier.ToArray();

        var result = StandardAudioFormatSupport.ProbeWave(carrier.AsMemory(3, wave.Length));

        Assert.NotNull(result);
        Assert.Equal(8d / 16000, result.Value.DurationSeconds);
        Assert.Equal(original, carrier);
    }

    /// <summary>Inserts an independently authored fmt chunk immediately before the fixture's first data chunk.</summary>
    /// <param name="wave">The independent original fixture, which is not modified.</param>
    /// <param name="formatTag">The replacement admission tag.</param>
    /// <param name="byteRate">The replacement average byte rate used for duration.</param>
    /// <returns>A complete fixture with both fmt chunks and unchanged original data and suffix.</returns>
    private static byte[] InsertLastFormat(byte[] wave, ushort formatTag, uint byteRate)
    {
        const int chunkBytes = 24;
        var offset = WavePassThroughTestData.DataOffset - 8;
        var result = new byte[wave.Length + chunkBytes];
        wave.AsSpan(0, offset).CopyTo(result);
        wave.AsSpan(offset).CopyTo(result.AsSpan(offset + chunkBytes));
        "fmt "u8.CopyTo(result.AsSpan(offset));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 4), 16);
        wave.AsSpan(WavePassThroughTestData.FormatOffset, 16).CopyTo(result.AsSpan(offset + 8));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 8), formatTag);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 16), byteRate);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4),
            BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(4)) + chunkBytes);
        return result;
    }
}
