using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks ASF source admission, metadata and ownership at the NMT adapter boundary.</summary>
public sealed class StandardAsfSourceProbeTests
{
    /// <summary>A fragmented forward cursor supplies metadata without materializing or retiring its source owner.</summary>
    [Fact]
    public async Task ForwardSourceReportsDurationAndClosesOnlyOpenedCursor()
    {
        var asf = BuildAsf();
        var original = asf.ToArray();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(asf, false),
            maximumRead: 3, exposeLength: false);
        using var source = new WavePassThroughTestSource("metadata.wma", () => cursor);

        var result = await StandardAudioFormatSupport.ProbeWindowsMediaAudioAsync(source,
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(2.5, result.Value.DurationSeconds);
        Assert.Equal(asf.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 65536);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.False(source.Disposed);
        Assert.Equal(original, asf);
    }

    /// <summary>The scanner distinguishes completed unknown-duration metadata from an unsupported container.</summary>
    /// <param name="knownDuration">Whether play duration exceeds preroll in the admitted container.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScannerReturnsCompletedMetadata(bool knownDuration)
    {
        var asf = BuildAsf(knownDuration);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(asf, false), exposeLength: false);
        using var source = new WavePassThroughTestSource("scanner.wma", () => cursor);

        var result = FormatProbeAudio.ProbeWindowsMediaAudioSource(source, out var metadata,
            TestContext.Current.CancellationToken);

        Assert.Equal(FormatProbe.FormatSupport.Supported, result.Support);
        Assert.Equal("Windows Media Audio", result.FormatName);
        Assert.Null(result.UnsupportedReason);
        Assert.NotNull(metadata);
        Assert.Equal(knownDuration ? 2.5 : (double?)null, metadata.Value.DurationSeconds);
        Assert.Equal(asf.Length, cursor.BytesRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Sliced memory and an independently opened seekable cursor retain the same original container and owner.</summary>
    [Fact]
    public async Task BorrowedMemoryWindowAndSeekableSourcePreserveCarrierBytes()
    {
        var asf = BuildAsf();
        byte[] carrier = [91, 92, 93, .. asf, 94, 95];
        var original = carrier.ToArray();
        var window = carrier.AsMemory(3, asf.Length);
        using var cursor = new BorrowedMemoryReadStream(window);
        using var source = new WavePassThroughTestSource("seekable.wma", () => cursor);

        var memoryResult = StandardAudioFormatSupport.ProbeWindowsMediaAudio(window);
        var sourceResult = await StandardAudioFormatSupport.ProbeWindowsMediaAudioAsync(source,
            TestContext.Current.CancellationToken);

        Assert.NotNull(memoryResult);
        Assert.NotNull(sourceResult);
        Assert.Equal(2.5, memoryResult.Value.DurationSeconds);
        Assert.Equal(memoryResult.Value.DurationSeconds, sourceResult.Value.DurationSeconds);
        Assert.False(cursor.CanRead);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Equal(original, carrier);
    }

    /// <summary>A video-only ASF is unsupported through both adapters and retains the existing diagnostic.</summary>
    [Fact]
    public async Task NonAudioContainerReturnsNullAndOriginalScannerReason()
    {
        var asf = BuildAsf(audioStream: false);
        using var directCursor = new WavePassThroughTestStream(new MemoryStream(asf, false), exposeLength: false);
        using var directSource = new WavePassThroughTestSource("not-audio.wma", () => directCursor);
        using var scannerCursor = new WavePassThroughTestStream(new MemoryStream(asf, false), exposeLength: false);
        using var scannerSource = new WavePassThroughTestSource("not-audio.wma", () => scannerCursor);

        Assert.Null(await StandardAudioFormatSupport.ProbeWindowsMediaAudioAsync(directSource,
            TestContext.Current.CancellationToken));
        var result = FormatProbeAudio.ProbeWindowsMediaAudioSource(scannerSource, out var metadata,
            TestContext.Current.CancellationToken);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("Windows Media Audio", result.FormatName);
        Assert.Equal("Not an ASF container with a valid audio stream", result.UnsupportedReason);
        Assert.Null(metadata);
        Assert.True(directCursor.Closed);
        Assert.True(scannerCursor.Closed);
        Assert.Equal(0, directSource.Reads);
        Assert.Equal(0, scannerSource.Reads);
        Assert.False(directSource.Disposed);
        Assert.False(scannerSource.Disposed);
    }

    /// <summary>Source faults propagate unchanged from the async adapter and become original-message scanner diagnostics.</summary>
    /// <param name="failureMode">Zero is opening I/O, one is mid-read I/O, and two is opening access denial.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SourceFailurePreservesIdentityAndScannerMessage(int failureMode)
    {
        Exception failure = failureMode == 2
            ? new UnauthorizedAccessException("Independent ASF source access denial.")
            : new IOException("Independent ASF source read failure.");
        var asf = BuildAsf();
        using var directCursor = new WavePassThroughTestStream(new MemoryStream(asf, false), exposeLength: false)
        {
            ReadFailure = failure,
            FailAfterBytes = 40
        };
        using var directSource = new WavePassThroughTestSource("unreadable.wma",
            () => failureMode == 1 ? directCursor : throw failure);
        using var scannerCursor = new WavePassThroughTestStream(new MemoryStream(asf, false), exposeLength: false)
        {
            ReadFailure = failure,
            FailAfterBytes = 40
        };
        using var scannerSource = new WavePassThroughTestSource("unreadable.wma",
            () => failureMode == 1 ? scannerCursor : throw failure);

        var actual = await Record.ExceptionAsync(() => StandardAudioFormatSupport.ProbeWindowsMediaAudioAsync(
            directSource, TestContext.Current.CancellationToken));
        var result = FormatProbeAudio.ProbeWindowsMediaAudioSource(scannerSource, out var metadata,
            TestContext.Current.CancellationToken);

        Assert.Same(failure, actual);
        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("Windows Media Audio", result.FormatName);
        Assert.Equal(failure.Message, result.UnsupportedReason);
        Assert.Null(metadata);
        Assert.Equal(failureMode == 1, directCursor.Closed);
        Assert.Equal(failureMode == 1, scannerCursor.Closed);
        Assert.Equal(0, directSource.Reads);
        Assert.Equal(0, scannerSource.Reads);
        Assert.False(directSource.Disposed);
        Assert.False(scannerSource.Disposed);
    }

    /// <summary>Both adapter boundaries retain the actual cancellation token and close only successfully opened cursors.</summary>
    /// <param name="beforeOpen">Whether the cancellation precedes admission instead of occurring during a read.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationPropagatesAcrossBothAdapters(bool beforeOpen)
    {
        using var directCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var scannerCancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var asf = BuildAsf();
        using var directCursor = new WavePassThroughTestStream(new MemoryStream(asf, false), exposeLength: false)
        {
            AfterRead = count =>
            {
                if (count >= 40)
                {
                    directCancellation.Cancel();
                }
            }
        };
        using var directSource = new WavePassThroughTestSource("cancel.wma", () => directCursor);
        using var scannerCursor = new WavePassThroughTestStream(new MemoryStream(asf, false), exposeLength: false)
        {
            AfterRead = count =>
            {
                if (count >= 40)
                {
                    scannerCancellation.Cancel();
                }
            }
        };
        using var scannerSource = new WavePassThroughTestSource("cancel.wma", () => scannerCursor);
        if (beforeOpen)
        {
            await directCancellation.CancelAsync();
            await scannerCancellation.CancelAsync();
        }

        var directFailure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StandardAudioFormatSupport.ProbeWindowsMediaAudioAsync(directSource, directCancellation.Token));
        var scannerFailure = Assert.ThrowsAny<OperationCanceledException>(() =>
            FormatProbeAudio.ProbeWindowsMediaAudioSource(scannerSource, out _, scannerCancellation.Token));

        Assert.Equal(directCancellation.Token, directFailure.CancellationToken);
        Assert.Equal(scannerCancellation.Token, scannerFailure.CancellationToken);
        Assert.Equal(beforeOpen ? 0 : 1, directSource.Opens);
        Assert.Equal(beforeOpen ? 0 : 1, scannerSource.Opens);
        Assert.Equal(!beforeOpen, directCursor.Closed);
        Assert.Equal(!beforeOpen, scannerCursor.Closed);
        Assert.Equal(0, directSource.Reads);
        Assert.Equal(0, scannerSource.Reads);
        Assert.False(directSource.Disposed);
        Assert.False(scannerSource.Disposed);
    }

    /// <summary>The public loose-path route preserves the WMA label and content gate without retaining file handles.</summary>
    /// <param name="valid">Whether the independent ASF has a valid audio stream instead of a truncated final data object.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublicPathProbeRetainsLabelAndGate(bool valid)
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "metadata.WmA");
        var asf = BuildAsf();
        if (!valid)
        {
            asf = asf[..^12];
        }

        await File.WriteAllBytesAsync(path, asf, TestContext.Current.CancellationToken);

        var result = FormatProbe.ProbeAudio(path);

        Assert.Equal("Windows Media Audio", result.FormatName);
        Assert.Equal(valid ? FormatProbe.FormatSupport.Supported : FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal(valid ? null : "Not an ASF container with a valid audio stream", result.UnsupportedReason);
        Assert.Equal(asf, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(asf.Length, exclusive.Length);
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    /// <summary>Authors a small ASF with independent identifiers, one stream, opaque packet bytes and a trailing suffix.</summary>
    /// <param name="knownDuration">Whether the declared duration exceeds preroll by exactly 2.5 seconds.</param>
    /// <param name="audioStream">Whether the media identifier denotes audio rather than video.</param>
    /// <returns>Original fixture bytes; no production writer or decoder constructs the container.</returns>
    private static byte[] BuildAsf(bool knownDuration = true, bool audioStream = true)
    {
        const int filePropertiesOffset = 30;
        const int filePropertiesSize = 104;
        const int streamPropertiesOffset = filePropertiesOffset + filePropertiesSize;
        const int streamPropertiesSize = 94;
        const int headerSize = streamPropertiesOffset + streamPropertiesSize;
        const int dataSize = 58;
        const int suffixSize = 9;
        var data = new byte[headerSize + dataSize + suffixSize];
        var fileId = new Guid("3eacdf67-cd2c-48f2-95a6-af88165c8c45").ToByteArray();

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
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(filePropertiesOffset + 64),
            knownDuration ? 30_000_000UL : 5_000_000UL);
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
        "ASF-tail!"u8.CopyTo(data.AsSpan(headerSize + dataSize));
        return data;
    }

    /// <summary>Writes the declared ASF identifier in its standard little-endian GUID byte representation.</summary>
    /// <param name="data">The independently allocated fixture under construction.</param>
    /// <param name="offset">The exact object or media-identifier offset.</param>
    /// <param name="identifier">The literal identifier from the ASF container layout.</param>
    private static void WriteGuid(byte[] data, int offset, string identifier) =>
        new Guid(identifier).ToByteArray().CopyTo(data, offset);
}
