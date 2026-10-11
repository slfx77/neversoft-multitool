using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks complete KAT source ownership and existing sample-output behavior through the shared operation.</summary>
public sealed class KatSourceConversionTests
{
    /// <summary>One bounded forward capture preserves each existing encoding and all established skipped-entry rules.</summary>
    /// <param name="bits">The existing sample encoding under test.</param>
    [Theory]
    [InlineData(4u)]
    [InlineData(8u)]
    [InlineData(16u)]
    public async Task ForwardSourcePreservesWavBytesAndSkippedEntries(uint bits)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank(bits, skipped: true, tail: 65_573);
        var expectedDirectory = Path.Combine(output.Path, "expected");
        var expected = KatExtractor.ExtractToWav(bank, "planned", expectedDirectory);
        Assert.True(expected.Success, expected.ErrorMessage);
        using var cursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 997, seekable: false);
        using var source = new WavePassThroughTestSource("original.kat", () => cursor);

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "original.kat", "KAT", output.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(result.Skipped);
        Assert.Equal(expected.SamplesWritten, result.SamplesWritten);
        Assert.Equal(1, result.SamplesWritten);
        var actual = Assert.Single(Directory.GetFiles(Path.Combine(output.Path, "planned")));
        Assert.Equal("000.wav", Path.GetFileName(actual));
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(expectedDirectory, "planned", "000.wav"),
                TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(actual, TestContext.Current.CancellationToken));
        Assert.Equal(bank.Length, cursor.BytesRead);
        Assert.InRange(cursor.MaximumRequested, 1, 64 * 1024);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Renamed physical sources use the new fallback; prepared bytes and same-stem physical files keep old routes.</summary>
    /// <param name="route">The original dispatch boundary under test.</param>
    [Theory]
    [InlineData("renamed")]
    [InlineData("prepared")]
    [InlineData("physical")]
    public async Task ExistingDispatchBoundariesPreserveNamesAndSourceReads(string route)
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        var path = Path.Combine(output.Path, "original.kat");
        await File.WriteAllBytesAsync(path, bank, TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(bank, bank.Length, seekable: false);
        using var source = new WavePassThroughTestSource("original.kat", () => cursor, path);
        var stem = route == "physical" ? "original" : "planned";
        var request = new AudioConversionRequest(source, "original.kat", "KAT", output.Path, stem)
        {
            Payload = route == "prepared" ? bank : null
        };

        var result = await new AudioConversionOperation().ExecuteAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, result.SamplesWritten);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(output.Path, stem)).Length);
        Assert.Equal(route == "renamed" ? 1 : 0, source.Opens);
        Assert.Equal(route == "renamed" ? bank.Length : 0, cursor.BytesRead);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>The full entry table is validated before any sample writes, preserving the exact truncation result.</summary>
    [Fact]
    public async Task LaterTruncatedEntryRetainsExistingResultWithoutOutput()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank()[..^1];
        var expected = KatExtractor.ExtractToWav(bank, "planned", output.Path);
        using var cursor = new BinkProbeTestStream(bank, bank.Length, seekable: false);
        using var source = new WavePassThroughTestSource("truncated.kat", () => cursor);

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "truncated.kat", "KAT", output.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(expected.ErrorMessage, result.ErrorMessage);
        Assert.Equal(0, result.SamplesWritten);
        Assert.True(cursor.Closed);
        Assert.Equal(bank.Length, cursor.BytesRead);
        Assert.False(Directory.Exists(Path.Combine(output.Path, "planned")));
    }

    /// <summary>A later input failure precedes even an empty valid bank; original close failure remains primary.</summary>
    /// <param name="closeFails">Whether cursor retirement also raises the original close exception.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateReadFailurePreservesIdentityAndOriginalClosePriority(bool closeFails)
    {
        using var output = new AudioConversionTestDirectory();
        var readFailure = new IOException("Original bank read failed.");
        var closeFailure = new IOException("Original bank close failed.");
        using var cursor = new BinkProbeTestStream(new byte[4], 20, maximumRead: 4, seekable: false)
        {
            FailAfterBytes = 4,
            ReadFailure = readFailure,
            CloseFailure = closeFails ? closeFailure : null
        };
        using var source = new WavePassThroughTestSource("empty.kat", () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "empty.kat", "KAT", output.Path, "planned"),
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
        Assert.False(Directory.Exists(Path.Combine(output.Path, "planned")));
        Assert.False(source.Disposed);
    }

    /// <summary>Original input closure must succeed before the extractor can create its output directory.</summary>
    [Fact]
    public async Task SourceCloseFailurePreventsOutputAdmission()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        var failure = new IOException("Bank cursor did not close.");
        using var cursor = new BinkProbeTestStream(bank, bank.Length) { CloseFailure = failure };
        using var source = new WavePassThroughTestSource("complete.kat", () => cursor);

        var actual = await Assert.ThrowsAsync<IOException>(() => new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "complete.kat", "KAT", output.Path, "planned"),
            TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(bank.Length, cursor.BytesRead);
        Assert.False(Directory.Exists(Path.Combine(output.Path, "planned")));
        Assert.False(source.Disposed);
    }

    /// <summary>An existing later output failure keeps the successful prefix file and the legacy failure/count result.</summary>
    [Fact]
    public async Task LaterOutputFailureKeepsCompletedSampleAndExistingResult()
    {
        using var output = new AudioConversionTestDirectory();
        var bank = CreateBank();
        Directory.CreateDirectory(Path.Combine(output.Path, "planned", "001.wav"));
        var expected = KatExtractor.ExtractToWav(bank, "planned", output.Path);
        var prefix = await File.ReadAllBytesAsync(Path.Combine(output.Path, "planned", "000.wav"),
            TestContext.Current.CancellationToken);
        using var cursor = new BinkProbeTestStream(bank, bank.Length, seekable: false);
        using var source = new WavePassThroughTestSource("partial.kat", () => cursor);

        var result = await new AudioConversionOperation().ExecuteAsync(
            new AudioConversionRequest(source, "partial.kat", "KAT", output.Path, "planned"),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(expected.ErrorMessage, result.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, result.SamplesWritten);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(prefix, await File.ReadAllBytesAsync(Path.Combine(output.Path, "planned", "000.wav"),
            TestContext.Current.CancellationToken));
        Assert.True(cursor.Closed);
        Assert.True(Directory.Exists(Path.Combine(output.Path, "planned", "001.wav")));
    }

    /// <summary>Cancellation during complete encoded drain retains the job token and closes input without output.</summary>
    [Fact]
    public async Task CaptureCancellationRetainsExactTokenAndNoOutput()
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        var bank = CreateBank(tail: 65_573);
        using var cursor = new BinkProbeTestStream(bank, bank.Length, maximumRead: 4096, seekable: false);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead >= 64 * 1024)
            {
                cancellation.Cancel();
            }
        };
        using var source = new WavePassThroughTestSource("cancel.kat", () => cursor);

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AudioConversionOperation().ExecuteAsync(
                new AudioConversionRequest(source, "cancel.kat", "KAT", output.Path, "planned"),
                cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeCount);
        Assert.True(cursor.BytesRead < bank.Length);
        Assert.False(Directory.Exists(Path.Combine(output.Path, "planned")));
        Assert.False(source.Disposed);
    }

    /// <summary>Canceling a prepared table read retains the token and caller-owned cursor without publishing samples.</summary>
    [Fact]
    public void TableCancellationRetainsExactTokenAndBorrowedInput()
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        var bank = CreateBank();
        using var cursor = new BinkProbeTestStream(bank, bank.Length);
        cursor.AfterRead = _ =>
        {
            if (cursor.BytesRead >= 48)
            {
                cancellation.Cancel();
            }
        };

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            KatExtractor.ExtractPreparedToWav(cursor, "planned", output.Path, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(cursor.CanRead);
        Assert.Equal(0, cursor.DisposeCount);
        Assert.False(Directory.Exists(Path.Combine(output.Path, "planned")));
    }

    /// <summary>Canceling admission of a later sample retains the earlier WAV and leaves prepared input borrowed.</summary>
    [Fact]
    public void SampleCancellationRetainsPublishedPrefixAndExactToken()
    {
        using var output = new AudioConversionTestDirectory();
        using var cancellation = new CancellationTokenSource();
        var bank = CreateBank();
        using var cursor = new BinkProbeTestStream(bank, bank.Length);
        cursor.BeforePositionSet = position =>
        {
            if (position == 94)
            {
                cancellation.Cancel();
            }
        };

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            KatExtractor.ExtractPreparedToWav(cursor, "planned", output.Path, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(File.Exists(Path.Combine(output.Path, "planned", "000.wav")));
        Assert.False(File.Exists(Path.Combine(output.Path, "planned", "001.wav")));
        Assert.True(cursor.CanRead);
        Assert.Equal(0, cursor.DisposeCount);
    }

    /// <summary>Authors fixed KAT table entries and independent sample bytes, with optional skipped entries and tail.</summary>
    /// <param name="bits">The first supported sample encoding.</param>
    /// <param name="skipped">Includes silent, empty, zero-rate and unsupported entries instead of a second valid sample.</param>
    /// <param name="tail">Unused bytes still required to complete original source admission.</param>
    /// <returns>The independently authored complete bank.</returns>
    private static byte[] CreateBank(uint bits = 16, bool skipped = false, int tail = 0)
    {
        (uint Bits, uint Rate, byte[] Data)[] entries = skipped
            ? [(bits, 22050, [0x34, 0x12]), (16, 22050, [0, 0]), (16, 22050, []),
                (16, 0, [0x34, 0x12]), (12, 22050, [0x34, 0x12])]
            : [(bits, 22050, [0x34, 0x12]), (16, 22050, [0x78, 0x56])];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((uint)entries.Length);
        var offset = (uint)(4 + entries.Length * 44);
        foreach (var entry in entries)
        {
            writer.Write(0u);
            writer.Write(offset);
            writer.Write((uint)entry.Data.Length);
            writer.Write(entry.Rate);
            writer.Write(0u);
            writer.Write(entry.Bits);
            writer.Write(0u);
            writer.Write(new byte[16]);
            offset += (uint)entry.Data.Length;
        }

        foreach (var entry in entries)
        {
            writer.Write(entry.Data);
        }

        writer.Write(new byte[tail]);
        return stream.ToArray();
    }
}
