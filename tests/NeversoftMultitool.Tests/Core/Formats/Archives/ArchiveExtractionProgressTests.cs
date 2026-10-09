using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Exercises the actual archive progress projection with retained extraction and delayed presentation callbacks.</summary>
public sealed class ArchiveExtractionProgressTests : IDisposable
{
    private static readonly byte[] First = [11, 12, 13];
    private static readonly byte[] Second = [21, 22, 23];
    private static readonly ExtractionStatus[] Partial = [ExtractionStatus.Done, ExtractionStatus.Pending];
    private static readonly ExtractionStatus[] Complete = [ExtractionStatus.Done, ExtractionStatus.Done];
    private static readonly ExtractionStatus[] LiveFour =
        [ExtractionStatus.Done, ExtractionStatus.Done, ExtractionStatus.Processing, ExtractionStatus.Pending];
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates this test's bounded output scope without copying any existing archive or private corpus.</summary>
    public ArchiveExtractionProgressTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "archive-progress-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>A later decoder failure preserves the real first output even when every live presentation callback is delayed.</summary>
    [Fact]
    public async Task DecoderFailureReconcilesCompletedRowsBeforeDelayedProgress()
    {
        var token = TestContext.Current.CancellationToken;
        await using var input = CreateInput(malformedSecond: true);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        var accounting = new ArchiveExtractionProgress(2);
        var rows = new ExtractionStatus[2];
        var percent = -1d;
        Action<int, ExtractionStatus> setRow = (index, status) => rows[index] = status;
        Action<double> setPercent = value => percent = value;
        var queued = new List<Action>();
        var request = new ArchiveExtractionRequest(input.InputPath, _directory,
            ArchiveExtractionFormat.CompressedPre, 2, (current, total) =>
            {
                accounting.RecordProcessed(current, total);
                queued.Add(() => accounting.ApplyLive(setRow, setPercent));
            }, lease);

        Assert.Throws<InvalidDataException>(() => ArchiveExtractionOperation.Execute(request, token));

        Assert.Single(queued);
        accounting.Complete(false, setRow, setPercent);
        Assert.Equal(Partial, rows);
        Assert.Equal(50, percent);
        Assert.Equal(First, await File.ReadAllBytesAsync(Output("first.bin"), token));
        Assert.False(File.Exists(Output("second.bin")));
        queued[0]();
        Assert.Equal(Partial, rows);
        Assert.Equal(50, percent);
    }

    /// <summary>Capturing a completed member before a throwing global reporter retains its real output without queued UI work.</summary>
    [Fact]
    public async Task ReportingFailureCannotErasePreviouslyCapturedCompletion()
    {
        var token = TestContext.Current.CancellationToken;
        await using var input = CreateInput(malformedSecond: false);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        var accounting = new ArchiveExtractionProgress(2);
        var rows = new ExtractionStatus[2];
        var percent = -1d;
        var failure = new IOException("The global progress reporter rejected the update.");
        var request = new ArchiveExtractionRequest(input.InputPath, _directory,
            ArchiveExtractionFormat.CompressedPre, 2, (current, total) =>
            {
                accounting.RecordProcessed(current, total);
                throw failure;
            }, lease);

        var observed = Assert.Throws<IOException>(() => ArchiveExtractionOperation.Execute(request, token));

        Assert.Same(failure, observed);
        accounting.Complete(false, (index, status) => rows[index] = status, value => percent = value);
        Assert.Equal(Partial, rows);
        Assert.Equal(50, percent);
        Assert.Equal(First, await File.ReadAllBytesAsync(Output("first.bin"), token));
        Assert.False(File.Exists(Output("second.bin")));
    }

    /// <summary>Canceling from first-entry completion preserves that output and clears any unfinished Processing state.</summary>
    [Fact]
    public async Task CancellationReconcilesCapturedPrefixAndSuppressesLateProgress()
    {
        var token = TestContext.Current.CancellationToken;
        await using var input = CreateInput(malformedSecond: false);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var accounting = new ArchiveExtractionProgress(2);
        var rows = new ExtractionStatus[2];
        var percent = -1d;
        Action<int, ExtractionStatus> setRow = (index, status) => rows[index] = status;
        Action<double> setPercent = value => percent = value;
        var queued = new List<Action>();
        var request = new ArchiveExtractionRequest(input.InputPath, _directory,
            ArchiveExtractionFormat.CompressedPre, 2, (current, total) =>
            {
                accounting.RecordProcessed(current, total);
                queued.Add(() => accounting.ApplyLive(setRow, setPercent));
                cancellation.Cancel();
            }, lease);

        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveExtractionOperation.Execute(request, cancellation.Token));

        Assert.Single(queued);
        queued[0]();
        Assert.Equal(ExtractionStatus.Processing, rows[1]);
        accounting.Complete(false, setRow, setPercent);
        Assert.Equal(Partial, rows);
        Assert.Equal(50, percent);
        queued[0]();
        Assert.Equal(Partial, rows);
        Assert.Equal(50, percent);
        Assert.Equal(First, await File.ReadAllBytesAsync(Output("first.bin"), token));
        Assert.False(File.Exists(Output("second.bin")));
    }

    /// <summary>A successful terminal projection cannot regress when old native callbacks execute in reverse order.</summary>
    [Fact]
    public async Task SuccessfulTerminalProjectionRejectsReversedQueuedCallbacks()
    {
        var token = TestContext.Current.CancellationToken;
        await using var input = CreateInput(malformedSecond: false);
        Assert.True(input.TryLoadListing(token));
        await using var lease = input.AcquireExtractionLease();
        var accounting = new ArchiveExtractionProgress(2);
        var rows = new ExtractionStatus[2];
        var percent = -1d;
        Action<int, ExtractionStatus> setRow = (index, status) => rows[index] = status;
        Action<double> setPercent = value => percent = value;
        var queued = new List<Action>();
        var request = new ArchiveExtractionRequest(input.InputPath, _directory,
            ArchiveExtractionFormat.CompressedPre, 2, (current, total) =>
            {
                accounting.RecordProcessed(current, total);
                queued.Add(() => accounting.ApplyLive(setRow, setPercent));
            }, lease);

        var result = ArchiveExtractionOperation.Execute(request, token);

        Assert.Equal(2, result.ProcessedEntryCount);
        Assert.Equal(2, queued.Count);
        accounting.Complete(true, setRow, setPercent);
        Assert.Equal(Complete, rows);
        Assert.Equal(100, percent);
        for (var index = queued.Count - 1; index >= 0; index--)
        {
            queued[index]();
            Assert.Equal(Complete, rows);
            Assert.Equal(100, percent);
        }
        Assert.Equal(First, await File.ReadAllBytesAsync(Output("first.bin"), token));
        Assert.Equal(Second, await File.ReadAllBytesAsync(Output("second.bin"), token));
    }

    /// <summary>A successful callback-free format still marks every listed row complete without inventing progress notifications.</summary>
    [Fact]
    public void CallbackFreeSuccessProjectsAllListedRowsAndSuppressesReentry()
    {
        var accounting = new ArchiveExtractionProgress(2);
        var rows = new ExtractionStatus[2];
        var progressCalls = 0;
        var percent = -1d;
        accounting.Complete(true, (index, status) =>
        {
            rows[index] = status;
            accounting.ApplyLive((_, _) => throw new InvalidOperationException("Terminal projection accepted live reentry."),
                _ => throw new InvalidOperationException("Terminal projection accepted live progress."));
        }, value =>
        {
            progressCalls++;
            percent = value;
        });

        Assert.Equal(Complete, rows);
        Assert.Equal(100, percent);
        Assert.Equal(1, progressCalls);
    }

    /// <summary>A failed terminal row observer preserves its exact error after attempting every other row and percentage.</summary>
    [Fact]
    public void TerminalObserverFailureStillAttemptsRemainingRowsAndProgress()
    {
        var accounting = new ArchiveExtractionProgress(2);
        var rows = new ExtractionStatus[2];
        var failure = new IOException("The first terminal row observer failed.");
        var percent = -1d;
        var progressCalls = 0;
        var liveCalls = 0;
        Action queued = () => accounting.ApplyLive((_, _) => liveCalls++, _ => liveCalls++);
        accounting.RecordProcessed(1, 2);

        var observed = Assert.Throws<IOException>(() => accounting.Complete(true, (index, status) =>
        {
            rows[index] = status;
            if (index == 0)
            {
                throw failure;
            }
        }, value =>
        {
            progressCalls++;
            percent = value;
        }));

        Assert.Same(failure, observed);
        Assert.Equal(Complete, rows);
        Assert.Equal(100, percent);
        Assert.Equal(1, progressCalls);
        queued();
        Assert.Equal(0, liveCalls);
        Assert.Equal(Complete, rows);
        Assert.Equal(100, percent);
    }

    /// <summary>Worker-side lower counts cannot regress the latest completed prefix before presentation or after failure.</summary>
    [Fact]
    public async Task WorkerHighWaterKeepsLatestPrefixAcrossDelayedLowerCounts()
    {
        var token = TestContext.Current.CancellationToken;
        var accounting = new ArchiveExtractionProgress(4);
        var rows = new ExtractionStatus[4];
        var percent = -1d;
        await Task.Run(() => accounting.RecordProcessed(2, 4), token);
        await Task.Run(() => accounting.RecordProcessed(1, 4), token);

        accounting.ApplyLive((index, status) => rows[index] = status, value => percent = value);

        Assert.Equal(LiveFour, rows);
        Assert.Equal(50, percent);
        accounting.Complete(false, (index, status) => rows[index] = status, value => percent = value);
        Assert.Equal(ExtractionStatus.Done, rows[0]);
        Assert.Equal(ExtractionStatus.Done, rows[1]);
        Assert.Equal(ExtractionStatus.Pending, rows[2]);
        Assert.Equal(ExtractionStatus.Pending, rows[3]);
        Assert.Equal(50, percent);
        accounting.RecordProcessed(4, 4);
        accounting.ApplyLive((_, _) => throw new InvalidOperationException("Completed projection accepted new progress."),
            _ => throw new InvalidOperationException("Completed projection changed its percentage."));
    }

    /// <summary>Creates one original retained PRE input with a raw first member and valid or malformed encoded second member.</summary>
    /// <param name="malformedSecond">Whether the second member decodes fewer bytes than its declared output size.</param>
    /// <returns>The owning input with a nonexistent naming-only path; the caller retains it through extraction.</returns>
    private RetainedArchiveInput CreateInput(bool malformedSecond)
    {
        var bytes = malformedSecond
            ? CompressedPreRetainedFixture.Build(3, ("assets/first.bin", First, First.Length, false, 1),
                ("assets/second.bin", new byte[] { 0xFF, 0x41 }, 4, true, 2))
            : CompressedPreRetainedFixture.Simple(3, ("assets/first.bin", First, false),
                ("assets/second.bin", Second, true));
        return new RetainedArchiveInput(new MemoryStream(bytes, writable: false),
            Path.Combine(_directory, "never-created", "fixture.pre"), ArchiveExtractionFormat.CompressedPre);
    }

    /// <summary>Returns the exact normal PRE output for one synthetic member.</summary>
    /// <param name="name">The basename below the fixture's assets folder.</param>
    /// <returns>The destination beneath the owned output scope.</returns>
    private string Output(string name) => Path.Combine(_directory, "fixture", "assets", name);

    /// <summary>Removes only this test's bounded outputs after all retained inputs and child references retire.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "archive-progress-");
}
