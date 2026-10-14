using NeversoftMultitool.CLI;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Nds;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Nds;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Exercises bounded owned capture and the recursive application's real failure-retention boundary.</summary>
public sealed class RecursiveUnpackerRetirementTests
{
    private static readonly byte[] MemberBytes = [11, 12, 13];
    private static readonly string[] InitialFailedAttempts = ["completed", "pending", "pending"];
    private static readonly string[] RetriedAttempts = ["completed", "pending", "pending", "pending", "source"];
    private static readonly string[] CommandFailedAttempts = ["pending"];
    private static readonly string[] CommandRetriedAttempts = ["pending", "pending", "source"];

    /// <summary>Each owning handler cancels during capture, publishes nothing and retains a failed original close.</summary>
    /// <param name="format">The owning handler whose original complete-file capture is now cancellable.</param>
    [Theory]
    [InlineData("CUT")]
    [InlineData("NDS")]
    [InlineData("SDAT")]
    public async Task CaptureCancellationRetainsOriginalCloseFailure(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = BuildArchive(format);
        var closeFailure = new IOException("Original archive close failed.");
        var source = new CutStreamingTestInput(bytes, bytes.Length, maximumRead: 7)
        {
            AfterRead = cancellation.Cancel,
            DisposeFailure = closeFailure
        };
        var preparation = new ArchiveSnapshotPreparation(source, format);
        var retirement = new RecursiveUnpackRetirement();
        var callbacks = 0;
        try
        {
            var failure = await Task.Run(() => Assert.Throws<OperationCanceledException>(() =>
                ArchiveSnapshotPreparation.RunOwned(preparation, () =>
                {
                    ExtractPrepared(format, preparation, directory.Path, (_, _) => callbacks++, cancellation.Token);
                    return true;
                }, "RecursiveTest.SourceCleanupFailure")), TestContext.Current.CancellationToken);

            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.Same(closeFailure, failure.Data["RecursiveTest.SourceCleanupFailure"]);
            Assert.True(retirement.Capture(failure));
            Assert.Same(failure, retirement.Failure);
            Assert.InRange(source.BytesRead, 1, bytes.LongLength - 1);
            Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
            Assert.Equal(1, source.DisposeAttempts);
            Assert.False(source.Closed);
            Assert.False(preparation.IsInitialized);
            Assert.Equal(0, callbacks);
            Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
            var readBytes = source.BytesRead;

            await RetireAsync(retirement);

            Assert.False(retirement.HasPending);
            Assert.Null(retirement.Failure);
            Assert.True(source.Closed);
            Assert.Equal(2, source.DisposeAttempts);
            Assert.Equal(readBytes, source.BytesRead);
        }
        finally
        {
            source.DisposeFailure = null;
            await RetireAsync(retirement);
            await RetireAsync(preparation);
        }
    }

    /// <summary>Marked failures stop admission, retain earlier output and retry prerequisites before the original source.</summary>
    /// <param name="cancel">Whether the primary is cooperative cancellation instead of an ordinary archive failure.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecursiveFailureStopsAdmissionAndRetainsCompletedOutput(bool cancel)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await CreateArchivesAsync(directory.Path, 3);
        List<string> calls = [];
        var cleanupFailure = new IOException("Prerequisite remains busy.");
        var prerequisite = new RecursiveUnpackRetirementProbe("pending", calls, cleanupFailure, failures: 2);
        var owner = new MediaInputOwner(new RecursiveUnpackRetirementProbe("completed", calls),
            prerequisite, new RecursiveUnpackRetirementProbe("source", calls));
        var retirement = new RecursiveUnpackRetirement();
        var primary = CreateFailure(cancel, cancellation.Token);
        primary.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        List<RecursiveUnpacker.ArchiveInfo> completed = [];
        var attempts = 0;
        try
        {
            Assert.Same(cleanupFailure, await Assert.ThrowsAsync<IOException>(() => RetireAsync(owner)));
            var actual = Record.Exception(() => RecursiveUnpacker.ExtractAll(directory.Path, null,
                completed.Add, SortPass, retirement, cancellation.Token, (path, _) =>
                {
                    attempts++;
                    if (attempts == 2)
                    {
                        if (cancel) { cancellation.Cancel(); }
                        throw primary;
                    }
                    WriteCompleted(path);
                }));

            Assert.Same(primary, actual);
            Assert.Same(primary, retirement.Failure);
            Assert.Equal(2, attempts);
            Assert.Equal(cancel ? 1 : 2, completed.Count);
            Assert.True(completed[0].Extracted);
            Assert.Equal(MemberBytes, await File.ReadAllBytesAsync(Path.Combine(directory.Path, "a", "member.bin"),
                TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(Path.Combine(directory.Path, "c")));
            Assert.Throws<InvalidOperationException>(() => RecursiveUnpacker.ExtractAll(directory.Path, null,
                null, null, retirement, TestContext.Current.CancellationToken));
            Assert.Same(cleanupFailure, await Assert.ThrowsAsync<IOException>(() => RetireAsync(retirement)));
            Assert.Equal(InitialFailedAttempts, calls);
            Assert.True(retirement.HasPending);

            await RetireAsync(retirement);

            Assert.Equal(RetriedAttempts, calls);
            Assert.False(retirement.HasPending);
        }
        finally
        {
            prerequisite.FailuresRemaining = 0;
            await RetireAsync(retirement);
            await RetireAsync(owner);
        }
    }

    /// <summary>The no-owner compatibility branch preserves a marked original even if its row observer also fails.</summary>
    [Fact]
    public async Task NoOwnerPreservesMarkedFailureAndSecondaryObserverError()
    {
        using var directory = new AudioConversionTestDirectory();
        await CreateArchivesAsync(directory.Path, 1);
        List<string> calls = [];
        var owner = new MediaInputOwner(new RecursiveUnpackRetirementProbe("source", calls));
        var primary = new IOException("Original extraction failed.");
        var observer = new InvalidOperationException("Row observer failed.");
        primary.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        try
        {
            var actual = Assert.Throws<IOException>(() => RecursiveUnpacker.ExtractAll(directory.Path, null,
                _ => throw observer, null, null, TestContext.Current.CancellationToken, (_, _) => throw primary));

            Assert.Same(primary, actual);
            Assert.Same(owner, actual.Data[StreamingMediaProcess.RetirementDataKey]);
            Assert.Same(observer, actual.Data["RecursiveUnpacker.CompletionFailure"]);
            Assert.Empty(calls);
        }
        finally { await RetireAsync(owner); }
    }

    /// <summary>Ordinary fully retired failures still produce error rows and allow later archives to complete.</summary>
    [Fact]
    public async Task UnmarkedFailurePreservesPartialSuccess()
    {
        using var directory = new AudioConversionTestDirectory();
        await CreateArchivesAsync(directory.Path, 3);
        var primary = new IOException("Bad archive bytes.");
        var attempts = 0;
        var retirement = new RecursiveUnpackRetirement();

        var rows = RecursiveUnpacker.ExtractAll(directory.Path, null, null, SortPass,
            retirement, TestContext.Current.CancellationToken, (path, _) =>
            {
                if (++attempts == 2) { throw primary; }
                WriteCompleted(path);
            });

        Assert.Equal(3, attempts);
        Assert.Equal(3, rows.Count);
        Assert.True(rows[0].Extracted);
        Assert.Equal(primary.Message, rows[1].Error);
        Assert.False(rows[1].Extracted);
        Assert.True(rows[2].Extracted);
        Assert.False(retirement.HasPending);
        Assert.Equal(MemberBytes, await File.ReadAllBytesAsync(Path.Combine(directory.Path, "c", "member.bin"),
            TestContext.Current.CancellationToken));
    }

    /// <summary>The same command owner reports failure until cleanup succeeds, admitting no new work during failed retries.</summary>
    /// <param name="cancel">Whether the command's original terminal result is cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommandRetainsCleanupAcrossExplicitInvocations(bool cancel)
    {
        using var directory = new AudioConversionTestDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await CreateArchivesAsync(directory.Path, 1);
        List<string> calls = [];
        var prerequisite = new RecursiveUnpackRetirementProbe("pending", calls, new IOException("Cleanup failed."), failures: 1);
        var owner = new MediaInputOwner(prerequisite, new RecursiveUnpackRetirementProbe("source", calls));
        var primary = CreateFailure(cancel, cancellation.Token);
        primary.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var retirement = new RecursiveUnpackRetirement();
        var attempts = 0;
        try
        {
            Assert.Equal(1, UnpackCommand.ExecuteOwned(directory.Path, false, retirement, cancellation.Token, (_, _) =>
            {
                attempts++;
                if (cancel) { cancellation.Cancel(); }
                throw primary;
            }));
            Assert.Same(primary, retirement.Failure);
            Assert.Empty(calls);

            Assert.Equal(1, UnpackCommand.ExecuteOwned(directory.Path, false, retirement,
                TestContext.Current.CancellationToken, (path, _) => { attempts++; WriteCompleted(path); }));
            Assert.Equal(1, attempts);
            Assert.Equal(CommandFailedAttempts, calls);
            Assert.True(retirement.HasPending);

            Assert.Equal(0, UnpackCommand.ExecuteOwned(directory.Path, false, retirement,
                TestContext.Current.CancellationToken, (path, _) => { attempts++; WriteCompleted(path); }));
            Assert.Equal(2, attempts);
            Assert.Equal(CommandRetriedAttempts, calls);
            Assert.False(retirement.HasPending);
        }
        finally
        {
            prerequisite.FailuresRemaining = 0;
            await RetireAsync(retirement);
            await RetireAsync(owner);
        }
    }

    /// <summary>Uses existing independently encoded small fixtures for each owning handler.</summary>
    /// <param name="format">The fixture format.</param><returns>One valid complete archive.</returns>
    private static byte[] BuildArchive(string format) => format switch
    {
        "CUT" => CutStreamingInputTests.Build((0, 0x05CA1497, MemberBytes)),
        "NDS" => NdsStreamingInputTests.BuildRom(),
        "SDAT" => SdatRetainedFixture.Create([MemberBytes]).Bytes,
        _ => throw new ArgumentException("Unknown fixture format.", nameof(format))
    };

    /// <summary>Calls the owning handler used by the physical recursive route, without changing parser behavior.</summary>
    /// <param name="format">The actual handler.</param><param name="preparation">The original owned capture.</param>
    /// <param name="output">The isolated destination.</param><param name="callback">The completed-member observer.</param>
    /// <param name="token">The cancellation request triggered by a real source read.</param>
    private static void ExtractPrepared(string format, ArchiveSnapshotPreparation preparation, string output,
        Action<int, int> callback, CancellationToken token)
    {
        switch (format)
        {
            case "CUT": CutArchive.ExtractFiles(preparation, "scene.cut.ps2", output, callback, token); break;
            case "NDS": NdsRomArchive.ExtractFiles(preparation, output, callback, token); break;
            case "SDAT": SdatArchive.ExtractFiles(preparation, output, callback, token); break;
            default: throw new ArgumentException("Unknown fixture format.", nameof(format));
        }
    }

    /// <summary>Creates a bounded extension-classified scan fixture; the explicit extraction adapter supplies its behavior.</summary>
    /// <param name="root">The isolated scan root.</param><param name="count">One to three archive identities.</param>
    /// <returns>Completion after every small placeholder is written.</returns>
    private static async Task CreateArchivesAsync(string root, int count)
    {
        for (var index = 0; index < count; index++)
        {
            await File.WriteAllBytesAsync(Path.Combine(root, $"{(char)('a' + index)}.wad"), MemberBytes,
                TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Stabilizes only the admitted pass order, independent of filesystem enumeration order.</summary>
    /// <param name="pass">The original pass ordinal.</param><param name="rows">The actual discovered identities.</param>
    private static void SortPass(int pass, List<RecursiveUnpacker.ArchiveInfo> rows)
        => rows.Sort((left, right) => StringComparer.Ordinal.Compare(left.FilePath, right.FilePath));

    /// <summary>Publishes a complete small member using the original recursive output naming rule.</summary>
    /// <param name="path">The original archive identity.</param>
    private static void WriteCompleted(string path)
    {
        var output = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "member.bin"), MemberBytes);
    }

    /// <summary>Selects the original failure type without wrapping or replacing its token.</summary>
    /// <param name="cancel">Whether to produce cooperative cancellation.</param><param name="token">Its original request token.</param>
    /// <returns>The exact exception later published by the extraction adapter.</returns>
    private static Exception CreateFailure(bool cancel, CancellationToken token)
        => cancel ? new OperationCanceledException(token) : new IOException("Original archive failure.");

    /// <summary>Awaits a fresh retirement attempt without double-consuming a ValueTask in assertion callbacks.</summary>
    /// <param name="owner">The same owner retained for explicit retry.</param><returns>The actual ordered attempt.</returns>
    private static async Task RetireAsync(IAsyncDisposable owner) => await owner.DisposeAsync();
}
