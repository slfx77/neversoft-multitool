// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks compressed playback-input preparation, borrowed-source ownership, and exact failure retirement.</summary>
public sealed class PsmfPreparedAudioTests
{
    /// <summary>The throwing writer preserves literal OMA bytes and the selected stream's original metadata.</summary>
    /// <param name="frameSize">The authored complete ATRAC frame extent.</param>
    [Theory]
    [InlineData(24)]
    [InlineData(568)]
    public void WriteOmaPreservesOriginalCompressedBodiesAndMetadata(int frameSize)
    {
        var first = PsmfTimingTestData.Frame(frameSize);
        var second = PsmfTimingTestData.Frame(frameSize);
        second.AsSpan(8).Fill(0x3D);
        var elementary = first.Concat(second).ToArray();
        var bytes = PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xE0), PsmfPlaybackTestData.Declaration(0xBD)],
            PsmfPlaybackTestData.Video(),
            PsmfTimingTestData.Packet(elementary.AsSpan(0, 7)),
            PsmfTimingTestData.Packet(elementary.AsSpan(7)));
        var original = bytes.ToArray();
        using var input = new MemoryStream(bytes, writable: false);
        using var directory = new AudioConversionTestDirectory();
        var outputPath = Path.Combine(directory.Path, "original.oma");

        var metadata = PsmfAudioExtractor.WriteOma(input, outputPath, TestContext.Current.CancellationToken);

        var expected = new byte[96 + 2 * (frameSize - 8)];
        "EA3\0"u8.CopyTo(expected);
        expected[5] = 96;
        expected[6] = byte.MaxValue;
        expected[7] = byte.MaxValue;
        expected[32] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(expected.AsSpan(34),
            checked((ushort)(0x2800 | (frameSize - 16) / 8)));
        first.AsSpan(8).CopyTo(expected.AsSpan(96));
        second.AsSpan(8).CopyTo(expected.AsSpan(96 + frameSize - 8));
        Assert.Equal(expected, File.ReadAllBytes(outputPath));
        Assert.Equal(new PsmfAudioProbeResult(true, 0, 2, 2, frameSize, 44_100, 2, 4096d / 44_100), metadata);
        Assert.True(input.CanRead);
        Assert.Equal(original, bytes);
    }

    /// <summary>Two preparations own distinct reopenable files and retire only their own file while leaving the source borrowed.</summary>
    /// <returns>Completion after both exact files have retired and repeated retirement has remained harmless.</returns>
    [Fact]
    public async Task PreparationOwnsUniqueReopenableStagesWithoutOwningItsSource()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var sentinelPath = Path.Combine(directory.Path, "unrelated.oma");
        byte[] sentinel = [9, 1, 7];
        await File.WriteAllBytesAsync(sentinelPath, sentinel, token);
        var frame = PsmfTimingTestData.Frame();
        var bytes = PsmfPlaybackTestData.Container([PsmfPlaybackTestData.Declaration(0xBD)],
            PsmfTimingTestData.Packet(frame));
        var original = bytes.ToArray();
        using var source = new MemoryStream(bytes, writable: false);
        await using var first = Assert.IsType<PsmfPreparedAudio>(PsmfAudioExtractor.PrepareAudio(source,
            directory.Path, TestContext.Current.CancellationToken));
        await using var second = Assert.IsType<PsmfPreparedAudio>(PsmfAudioExtractor.PrepareAudio(source,
            directory.Path, TestContext.Current.CancellationToken));

        Assert.NotEqual(first.PreparedPath, second.PreparedPath);
        Assert.Equal(Path.GetFullPath(directory.Path), Path.GetDirectoryName(first.PreparedPath));
        Assert.Equal(Path.GetFullPath(directory.Path), Path.GetDirectoryName(second.PreparedPath));
        Assert.Equal(".oma", Path.GetExtension(first.PreparedPath));
        Assert.Equal(new PsmfAudioProbeResult(true, 0, 1, 1, 24, 44_100, 2, 2048d / 44_100), first.Metadata);
        Assert.Equal(first.Metadata, second.Metadata);
        using (var reopened = File.OpenRead(first.PreparedPath))
        {
            Assert.Equal(112, reopened.Length);
            reopened.Position = 96;
            var body = new byte[16];
            await reopened.ReadExactlyAsync(body, token);
            Assert.Equal(frame.AsSpan(8).ToArray(), body);
        }
        Assert.Equal(await File.ReadAllBytesAsync(first.PreparedPath, token),
            await File.ReadAllBytesAsync(second.PreparedPath, token));
        Assert.True(source.CanRead);

        await first.DisposeAsync();
        await first.DisposeAsync();

        Assert.False(File.Exists(first.PreparedPath));
        Assert.True(File.Exists(second.PreparedPath));
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(sentinelPath, token));
        Assert.True(source.CanRead);
        Assert.Equal(original, bytes);

        await second.DisposeAsync();
        await second.DisposeAsync();

        Assert.False(File.Exists(second.PreparedPath));
        Assert.Equal([sentinelPath], Directory.GetFiles(directory.Path));
    }

    /// <summary>Silent sources require no OMA and create neither a requested child directory nor a file.</summary>
    /// <param name="prepare">Whether the owning preparation rather than the direct writer is called.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VideoOnlyDoesNotCreateAnOutputDirectory(bool prepare)
    {
        using var directory = new AudioConversionTestDirectory();
        var outputDirectory = Path.Combine(directory.Path, "must-not-exist");
        using var source = new MemoryStream(PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xE0)], PsmfPlaybackTestData.Video()), writable: false);

        if (prepare)
        {
            Assert.Null(PsmfAudioExtractor.PrepareAudio(source, outputDirectory, TestContext.Current.CancellationToken));
        }
        else
        {
            Assert.Equal(PsmfAudioProbeResult.Empty, PsmfAudioExtractor.WriteOma(source,
                Path.Combine(outputDirectory, "silent.oma"), TestContext.Current.CancellationToken));
        }

        Assert.False(Directory.Exists(outputDirectory));
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
        Assert.True(source.CanRead);
    }

    /// <summary>Malformed audio keeps its established exact diagnostic and cannot touch an existing output or create a preparation directory.</summary>
    /// <param name="prepare">Whether the owning preparation rather than the direct writer is called.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedAudioFailsBeforeOutputPublication(bool prepare)
    {
        using var directory = new AudioConversionTestDirectory();
        var outputDirectory = Path.Combine(directory.Path, "must-not-exist");
        var priorPath = Path.Combine(directory.Path, "prior.oma");
        byte[] prior = [1, 4, 9];
        File.WriteAllBytes(priorPath, prior);
        var frame = PsmfTimingTestData.Frame();
        var bytes = PsmfPlaybackTestData.Container([PsmfPlaybackTestData.Declaration(0xBD)],
            PsmfTimingTestData.Packet(frame.AsSpan(0, frame.Length - 1)));
        var original = bytes.ToArray();
        using var source = new MemoryStream(bytes, writable: false);

        var failure = prepare
            ? Assert.Throws<InvalidDataException>(() => PsmfAudioExtractor.PrepareAudio(source, outputDirectory,
                TestContext.Current.CancellationToken))
            : Assert.Throws<InvalidDataException>(() => PsmfAudioExtractor.WriteOma(source, priorPath,
                TestContext.Current.CancellationToken));

        Assert.Equal("PSMF ATRAC3+ stream ends in a partial frame", failure.Message);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.Equal(prior, File.ReadAllBytes(priorPath));
        Assert.Equal([priorPath], Directory.GetFiles(directory.Path));
        Assert.True(source.CanRead);
        Assert.Equal(original, bytes);
    }

    /// <summary>Original source read failures remain the same exception and cannot become codec-decline results.</summary>
    /// <param name="prepare">Whether the owning preparation rather than the direct writer is called.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalReadFailureRemainsPrimaryWithoutOwningTheSource(bool prepare)
    {
        using var directory = new AudioConversionTestDirectory();
        var outputDirectory = Path.Combine(directory.Path, "must-not-exist");
        var readFailure = new IOException("The original PSMF source is unavailable.");
        using var source = new AudioRetirementTestStream(PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xBD)], PsmfPlaybackTestData.Audio())) { ReadFailure = readFailure };

        var actual = prepare
            ? Assert.Throws<IOException>(() => PsmfAudioExtractor.PrepareAudio(source, outputDirectory,
                TestContext.Current.CancellationToken))
            : Assert.Throws<IOException>(() => PsmfAudioExtractor.WriteOma(source,
                Path.Combine(outputDirectory, "failed.oma"), TestContext.Current.CancellationToken));

        Assert.Same(readFailure, actual);
        Assert.False(Directory.Exists(outputDirectory));
        Assert.False(source.Closed);
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>Pre-canceled work neither reads the borrowed cursor nor creates an output directory.</summary>
    /// <param name="prepare">Whether the owning preparation rather than the direct writer is called.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCancellationPreservesTheTokenWithoutSourceAccess(bool prepare)
    {
        using var directory = new AudioConversionTestDirectory();
        var outputDirectory = Path.Combine(directory.Path, "must-not-exist");
        using var source = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame()), 1);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var failure = prepare
            ? Assert.ThrowsAny<OperationCanceledException>(() => PsmfAudioExtractor.PrepareAudio(source,
                outputDirectory, cancellation.Token))
            : Assert.ThrowsAny<OperationCanceledException>(() => PsmfAudioExtractor.WriteOma(source,
                Path.Combine(outputDirectory, "canceled.oma"), cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, source.BytesRead);
        Assert.False(source.Closed);
        Assert.False(Directory.Exists(outputDirectory));
    }

    /// <summary>Cancellation during real validation or compressed copying retires the exact stage while retaining the borrowed cursor.</summary>
    /// <param name="duringCopy">Whether cancellation waits until a real output file has opened.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreparationCancellationLeavesNoStage(bool duringCopy)
    {
        using var directory = new AudioConversionTestDirectory();
        var outputDirectory = Path.Combine(directory.Path, "prepared");
        using var source = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(568)),
            3, maximumRead: 7);
        using var cancellation = new CancellationTokenSource();
        var outputObserved = false;
        source.AfterRead = _ =>
        {
            outputObserved = Directory.Exists(outputDirectory) && Directory.EnumerateFiles(outputDirectory).Any();
            if (!duringCopy || outputObserved)
            {
                cancellation.Cancel();
            }
        };

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
            PsmfAudioExtractor.PrepareAudio(source, outputDirectory, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(duringCopy, outputObserved);
        Assert.True(source.BytesRead > 0);
        Assert.False(source.Closed);
        if (Directory.Exists(outputDirectory))
        {
            Assert.Empty(Directory.GetFileSystemEntries(outputDirectory));
        }
        source.AfterRead = null;
        Assert.NotNull(PsmfAudioExtractor.Probe(source, TestContext.Current.CancellationToken));
    }

    /// <summary>A source failure after the output opens remains primary and removes only that failed preparation.</summary>
    [Fact]
    public void CopyReadFailureRetiresItsStageAndPreservesTheOriginalException()
    {
        using var directory = new AudioConversionTestDirectory();
        var readFailure = new IOException("The PSMF cursor failed during compressed copying.");
        var sentinelPath = Path.Combine(directory.Path, "unrelated.oma");
        byte[] sentinel = [3, 1, 4];
        File.WriteAllBytes(sentinelPath, sentinel);
        using var source = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(568)),
            3, maximumRead: 7);
        var outputObserved = false;
        source.AfterRead = _ =>
        {
            if (Directory.EnumerateFiles(directory.Path).Any(path => path != sentinelPath))
            {
                outputObserved = true;
                throw readFailure;
            }
        };

        var failure = Assert.Throws<IOException>(() => PsmfAudioExtractor.PrepareAudio(source,
            directory.Path, TestContext.Current.CancellationToken));

        Assert.Same(readFailure, failure);
        Assert.True(outputObserved);
        Assert.False(source.Closed);
        Assert.Equal([sentinelPath], Directory.GetFiles(directory.Path));
        Assert.Equal(sentinel, File.ReadAllBytes(sentinelPath));
        source.AfterRead = null;
        Assert.NotNull(PsmfAudioExtractor.Probe(source, TestContext.Current.CancellationToken));
    }

    /// <summary>A real read-only stage retains independent cleanup ownership without replacing the source failure that caused preparation to stop.</summary>
    /// <returns>Completion after clearing the original stage's read-only attribute and explicitly retrying its retained owner.</returns>
    [Fact]
    public async Task FailedPreparationRetainsItsOriginalFailureAndRetryableStage()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows read-only deletion denial is required for this retirement check.");
        var token = TestContext.Current.CancellationToken;
        using var directory = new AudioConversionTestDirectory();
        var sentinelPath = Path.Combine(directory.Path, "unrelated.oma");
        byte[] sentinel = [8, 6, 7];
        await File.WriteAllBytesAsync(sentinelPath, sentinel, token);
        var readFailure = new IOException("The original PSMF cursor failed after its OMA stage opened.");
        using var source = new PsmfGeneratedInput(PsmfTimingTestData.Packet(PsmfTimingTestData.Frame(568)),
            3, maximumRead: 7);
        string? stagePath = null;
        IAsyncDisposable? retirement = null;
        source.AfterRead = _ =>
        {
            var openedPath = Directory.EnumerateFiles(directory.Path, ".nmt-psmf-*.oma").SingleOrDefault();
            if (openedPath is not null)
            {
                stagePath = openedPath;
                File.SetAttributes(openedPath, File.GetAttributes(openedPath) | FileAttributes.ReadOnly);
                throw readFailure;
            }
        };

        try
        {
            var actual = Assert.Throws<IOException>(() => PsmfAudioExtractor.PrepareAudio(source,
                directory.Path, TestContext.Current.CancellationToken));
            retirement = actual.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable;

            Assert.Same(readFailure, actual);
            Assert.NotNull(stagePath);
            Assert.Equal(stagePath, actual.Data[PsmfAudioExtractor.PreparedInputPathDataKey]);
            Assert.IsType<UnauthorizedAccessException>(actual.Data[PsmfAudioExtractor.InputCleanupDataKey]);
            Assert.NotNull(retirement);
            Assert.True(File.Exists(stagePath));
            Assert.True((File.GetAttributes(stagePath) & FileAttributes.ReadOnly) != 0);
            Assert.False(source.Closed);
            Assert.Equal(sentinel, await File.ReadAllBytesAsync(sentinelPath, token));

            File.SetAttributes(stagePath, File.GetAttributes(stagePath) & ~FileAttributes.ReadOnly);
            await retirement.DisposeAsync();
            await retirement.DisposeAsync();

            Assert.False(File.Exists(stagePath));
        }
        finally
        {
            source.AfterRead = null;
            if (stagePath is not null && File.Exists(stagePath))
            {
                File.SetAttributes(stagePath, File.GetAttributes(stagePath) & ~FileAttributes.ReadOnly);
            }
            if (retirement is not null)
            {
                await retirement.DisposeAsync();
            }
        }

        Assert.Equal([sentinelPath], Directory.GetFiles(directory.Path));
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(sentinelPath, token));
        Assert.False(source.Closed);
        Assert.NotNull(PsmfAudioExtractor.Probe(source, TestContext.Current.CancellationToken));
    }

    /// <summary>A real Windows sharing violation retains the same stage for deletion after its reader releases the file.</summary>
    /// <returns>Completion after the original failed deletion has been retried successfully and idempotently.</returns>
    [Fact]
    public async Task FailedWindowsRetirementCanRetryTheSamePreparedFile()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows sharing denial is required for this retirement check.");
        using var directory = new AudioConversionTestDirectory();
        using var source = new MemoryStream(PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xBD)], PsmfPlaybackTestData.Audio()), writable: false);
        await using var prepared = Assert.IsType<PsmfPreparedAudio>(PsmfAudioExtractor.PrepareAudio(source,
            directory.Path, TestContext.Current.CancellationToken));
        var path = prepared.PreparedPath;
        using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<IOException>(() => prepared.DisposeAsync().AsTask());
            Assert.True(File.Exists(path));
            Assert.Equal(path, prepared.PreparedPath);
            Assert.Equal(112, reader.Length);
            Assert.True(source.CanRead);
        }

        await prepared.DisposeAsync();
        await prepared.DisposeAsync();

        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
        Assert.True(source.CanRead);
    }
}
