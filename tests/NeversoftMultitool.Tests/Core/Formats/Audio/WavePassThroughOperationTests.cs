using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exercises actual WAV staging through source cursors, byte preservation and failure boundaries.</summary>
public sealed class WavePassThroughOperationTests
{
    /// <summary>Fragmented seekable and forward-only inputs retain every metadata, pad, sample and suffix byte.</summary>
    /// <param name="exposeLength">Whether the cursor exposes an expected remaining length.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StreamingRetainsCompleteContainerWithoutReadingCompatibilityBytes(bool exposeLength)
    {
        using var directory = new AudioConversionTestDirectory();
        var bytes = WavePassThroughTestData.Build();
        var original = bytes.ToArray();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(bytes, writable: false), exposeLength: exposeLength);
        using var source = new WavePassThroughTestSource("original.name.wav", () => cursor);

        var result = await Execute(source, directory.Path, "planned.name");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(
            Path.Combine(directory.Path, "planned.name.wav"), TestContext.Current.CancellationToken));
        Assert.Equal(original, bytes);
        Assert.Equal(bytes.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 65536);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Single(Directory.GetFiles(directory.Path));
    }

    /// <summary>The opened cursor's current position defines the payload, including its captured remaining extent.</summary>
    [Fact]
    public async Task PositionedCursorDoesNotRewindOrCountPrefixAsWave()
    {
        using var directory = new AudioConversionTestDirectory();
        var wave = WavePassThroughTestData.Build();
        byte[] carrier = [91, 92, 93, .. wave];
        var memory = new MemoryStream(carrier, writable: false) { Position = 3 };
        using var cursor = new WavePassThroughTestStream(memory);
        using var source = new WavePassThroughTestSource("positioned.wav", () => cursor);

        var result = await Execute(source, directory.Path);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(wave, await File.ReadAllBytesAsync(
            Path.Combine(directory.Path, "result.wav"), TestContext.Current.CancellationToken));
        Assert.Equal(wave.Length, cursor.BytesRead);
        Assert.True(cursor.Closed);
    }

    /// <summary>Prepared WAV bytes still win over an absent physical source and never open or retire its owner.</summary>
    [Fact]
    public async Task PreparedPayloadRetainsPrecedenceAndCaseInsensitiveRoute()
    {
        using var directory = new AudioConversionTestDirectory();
        var wave = WavePassThroughTestData.Build();
        using var source = new WavePassThroughTestSource("absent.wav",
            () => throw new IOException("Prepared payload must not open this source."),
            Path.Combine(directory.Path, "absent.wav"));
        var request = new AudioConversionRequest(source, source.EntryName, "wAv", directory.Path, "prepared")
        {
            Payload = wave
        };

        var result = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(wave, await File.ReadAllBytesAsync(
            Path.Combine(directory.Path, "prepared.wav"), TestContext.Current.CancellationToken));
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Publication can replace the input path because the owned read cursor is closed first.</summary>
    [Fact]
    public void SynchronousWorkerBridgeClosesCursorBeforeReplacingSameSourcePath()
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, "same.wav");
        var wave = WavePassThroughTestData.Build();
        File.WriteAllBytes(path, wave);
        WavePassThroughTestStream? cursor = null;
        using var source = new WavePassThroughTestSource("same.wav", () =>
        {
            cursor = new WavePassThroughTestStream(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read));
            return cursor;
        }, path);

        var result = AudioConversionOperation.Execute(
            new AudioConversionRequest(source, source.EntryName, "WaV", directory.Path, "same"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.NotNull(cursor);
        Assert.True(cursor.Closed);
        Assert.Equal(wave, File.ReadAllBytes(path));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(wave.Length, exclusive.Length);
        Assert.Single(Directory.GetFiles(directory.Path));
        Assert.False(source.Disposed);
    }

    /// <summary>Malformed ordinary WAVE retains the original skipped message and creates no output file.</summary>
    /// <param name="invalidTag">Whether to invalidate fmt instead of truncating the declared data payload.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MalformedWaveIsSkippedWithoutPublication(bool invalidTag)
    {
        using var directory = new AudioConversionTestDirectory();
        var wave = WavePassThroughTestData.Build();
        if (invalidTag)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(WavePassThroughTestData.FormatOffset), 0);
        }
        else
        {
            wave = wave[..(WavePassThroughTestData.DataOffset + 1)];
        }

        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, writable: false));
        using var source = new WavePassThroughTestSource("malformed.wav", () => cursor);

        var result = await Execute(source, directory.Path);

        Assert.True(result.Skipped);
        Assert.False(result.Success);
        Assert.Equal("Not a complete, playable RIFF/WAVE file", result.ErrorMessage);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>Cancellation before opening leaves the source and existing output untouched.</summary>
    [Fact]
    public async Task PreCancellationDoesNotOpenInput()
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "result.wav");
        await File.WriteAllBytesAsync(destination, new byte[] { 71 }, TestContext.Current.CancellationToken);
        using var source = new WavePassThroughTestSource("cancel.wav", () => throw new IOException("Unexpected open."));
        var token = new CancellationToken(true);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Execute(source, directory.Path, token: token));

        Assert.Equal(token, error.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.Equal(new byte[] { 71 }, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.False(source.Disposed);
    }

    /// <summary>A mid-copy cancellation removes staging, retains the old output, and closes only the owned cursor.</summary>
    [Fact]
    public async Task MidReadCancellationRetainsDestinationAndClosesCursor()
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "result.wav");
        await File.WriteAllBytesAsync(destination, new byte[] { 72 }, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(WavePassThroughTestData.Build(4096), false))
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

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Execute(source, directory.Path, token: cancellation.Token));

        Assert.True(cursor.BytesRead >= 200);
        Assert.True(cursor.Closed);
        Assert.Equal(new byte[] { 72 }, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
        Assert.False(source.Disposed);
    }

    /// <summary>Opening and mid-read failures retain their original exception identity outside output-result handling.</summary>
    /// <param name="failOpening">Whether failure occurs before a cursor is returned.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SourceIoFailuresPropagateWithoutReplacingDestination(bool failOpening)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "result.wav");
        await File.WriteAllBytesAsync(destination, new byte[] { 73 }, TestContext.Current.CancellationToken);
        var failure = new IOException("Independent source read failure.");
        using var cursor = new WavePassThroughTestStream(new MemoryStream(WavePassThroughTestData.Build(1024), false))
        {
            ReadFailure = failure,
            FailAfterBytes = 180
        };
        using var source = new WavePassThroughTestSource("fault.wav", () => failOpening ? throw failure : cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => Execute(source, directory.Path));

        Assert.Same(failure, actual);
        Assert.Equal(!failOpening, cursor.Closed);
        Assert.Equal(new byte[] { 73 }, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
        Assert.False(source.Disposed);
    }

    /// <summary>Staging creation and final publication failures become error results without deleting earlier content.</summary>
    /// <param name="failPublication">Whether a directory conflicts with the final filename instead of the parent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutputFailuresRemainResultsAndLeaveNoTemporaryFiles(bool failPublication)
    {
        using var directory = new AudioConversionTestDirectory();
        var output = directory.Path;
        string retained;
        if (failPublication)
        {
            var conflict = Path.Combine(output, "result.wav");
            Directory.CreateDirectory(conflict);
            retained = Path.Combine(conflict, "earlier.bin");
        }
        else
        {
            output = Path.Combine(output, "parent-is-file");
            retained = output;
        }

        await File.WriteAllBytesAsync(retained, new byte[] { 74 }, TestContext.Current.CancellationToken);
        using var cursor = new WavePassThroughTestStream(new MemoryStream(WavePassThroughTestData.Build(), false));
        using var source = new WavePassThroughTestSource("output-fault.wav", () => cursor);

        var result = await Execute(source, output);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal(new byte[] { 74 }, await File.ReadAllBytesAsync(retained, TestContext.Current.CancellationToken));
        Assert.Equal(retained, Assert.Single(Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories)));
        Assert.True(cursor.Closed);
        Assert.False(source.Disposed);
    }

    /// <summary>A captured remaining-length disagreement prevents publication even when the RIFF itself is valid.</summary>
    /// <param name="lengthDelta">Positive means premature EOF; negative means growth beyond the captured extent.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task ChangedKnownLengthPreservesExistingDestination(int lengthDelta)
    {
        using var directory = new AudioConversionTestDirectory();
        var destination = Path.Combine(directory.Path, "result.wav");
        await File.WriteAllBytesAsync(destination, new byte[] { 75 }, TestContext.Current.CancellationToken);
        var wave = WavePassThroughTestData.Build();
        using var cursor = new WavePassThroughTestStream(new MemoryStream(wave, false))
        {
            ReportedLength = wave.Length + lengthDelta
        };
        using var source = new WavePassThroughTestSource("changed.wav", () => cursor);

        var result = await Execute(source, directory.Path);

        Assert.False(result.Success);
        Assert.False(result.Skipped);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.True(cursor.Closed);
        Assert.Equal(new byte[] { 75 }, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.GetFiles(directory.Path)));
    }

    /// <summary>Runs the actual asynchronous operation with the caller's exact source, stem and cancellation token.</summary>
    /// <param name="source">The test source retained by the caller.</param>
    /// <param name="output">The intended output directory.</param>
    /// <param name="stem">The planned filename stem.</param>
    /// <param name="token">An optional test cancellation token; otherwise the current test token.</param>
    /// <returns>The operation's original conversion result.</returns>
    private static Task<AudioConvertResult> Execute(WavePassThroughTestSource source, string output,
        string stem = "result", CancellationToken? token = null) => new AudioConversionOperation().ExecuteAsync(
        new AudioConversionRequest(source, source.EntryName, "wAv", output, stem), token ?? TestContext.Current.CancellationToken);
}
