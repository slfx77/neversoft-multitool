using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class MeshPreviewAdmissionTests
{
    private const string InputOwnership =
        "PrepareAsync owns the input on entry. The test observes its disposal, including deliberate disposal failures.";

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task PendingPreparationRetainsAcceptedChoiceUntilInputRetiresAndPublicationSucceeds()
    {
        var admission = new MeshPreviewAdmission<object>();
        var accepted = Accept(admission);
        var next = admission.Begin(new object());
        var releaseRead = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new Input(async () => { closing.SetResult(); await releaseClose.Task; });
        var work = admission.PrepareAsync(next, input, _ => releaseRead.Task, () => true,
            TestContext.Current.CancellationToken);

        Assert.Same(accepted, admission.Accepted);
        var content = new object();
        releaseRead.SetResult(content);
        await closing.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(work.IsCompleted);
        Assert.Same(accepted, admission.Accepted);
        releaseClose.SetResult();
        Assert.Same(content, await work.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(1, input.CloseCount);
        Assert.Same(accepted, admission.Accepted);

        Assert.True(admission.TryBeginHandoff(next));
        Assert.Null(admission.Accepted);
        Assert.True(admission.TryAccept(next));
        Assert.Same(next.Choice, admission.Accepted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task ReadFailureAndCancellationRetireInputWithoutWithdrawingAcceptedChoice(bool cancel)
    {
        var admission = new MeshPreviewAdmission<object>();
        var accepted = Accept(admission);
        var next = admission.Begin(new object());
        var input = new Input();
        var failure = cancel ? (Exception)new OperationCanceledException() : new InvalidDataException("bad clip");
        var caught = await Record.ExceptionAsync(() => admission.PrepareAsync<object>(next, input,
            _ => Task.FromException<object?>(failure), () => true, TestContext.Current.CancellationToken));
        Assert.Same(failure, caught);
        Assert.Equal(1, input.CloseCount);
        Assert.True(admission.TryReject(next, retainAccepted: true));
        Assert.Same(accepted, admission.Accepted);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task NullPreparedContentDoesNotConferPublicationAuthority()
    {
        var admission = new MeshPreviewAdmission<object>();
        var accepted = Accept(admission);
        var next = admission.Begin(new object());
        var input = new Input();
        Assert.Null(await admission.PrepareAsync<object>(next, input, _ => Task.FromResult<object?>(null),
            () => true, TestContext.Current.CancellationToken));
        Assert.True(admission.TryReject(next, retainAccepted: true));
        Assert.False(admission.TryAccept(next));
        Assert.Same(accepted, admission.Accepted);
        Assert.Equal(1, input.CloseCount);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task ReadAndCloseFailuresKeepBothCausesAndAcceptedChoice()
    {
        var admission = new MeshPreviewAdmission<object>();
        var accepted = Accept(admission);
        var next = admission.Begin(new object());
        var read = new InvalidDataException("bad clip");
        var close = new IOException("reader still held");
        var input = new Input(() => Task.FromException(close));
        var error = await Assert.ThrowsAsync<AggregateException>(() => admission.PrepareAsync<object>(next, input,
            _ => Task.FromException<object?>(read), () => true, TestContext.Current.CancellationToken));
        Assert.Collection(error.InnerExceptions, first => Assert.Same(read, first), second => Assert.Same(close, second));
        Assert.Equal(1, input.CloseCount);
        Assert.Same(accepted, admission.Accepted);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task CleanupFailureAfterSuccessfulPreparationDoesNotReturnCandidate()
    {
        var admission = new MeshPreviewAdmission<object>();
        var accepted = Accept(admission);
        var next = admission.Begin(new object());
        var close = new IOException("close failed");
        var input = new Input(() => Task.FromException(close));
        var error = await Assert.ThrowsAsync<IOException>(() => admission.PrepareAsync(next, input,
            _ => Task.FromResult<object?>(new object()), () => true, TestContext.Current.CancellationToken));
        Assert.Same(close, error);
        Assert.Equal(1, input.CloseCount);
        Assert.Same(accepted, admission.Accepted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task NewChoiceOrSourceResetDuringCleanupRejectsCompletedOldPreparation(bool resetSource)
    {
        var admission = new MeshPreviewAdmission<object>();
        _ = Accept(admission);
        var next = admission.Begin(new object());
        var currentSource = true;
        object? newer = null;
        var input = new Input(() =>
        {
            if (resetSource) { currentSource = false; admission.Clear(); }
            else { newer = Accept(admission); }
            return Task.CompletedTask;
        });
        Assert.Null(await admission.PrepareAsync(next, input, _ => Task.FromResult<object?>(new object()),
            () => currentSource, TestContext.Current.CancellationToken));
        Assert.False(admission.TryAccept(next));
        Assert.False(admission.TryReject(next, retainAccepted: false));
        Assert.Same(newer, admission.Accepted);
        Assert.Equal(1, input.CloseCount);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task SameChoiceWithNewOptionsSupersedesEarlierDelayedAttempt()
    {
        var admission = new MeshPreviewAdmission<object>();
        var accepted = Accept(admission);
        var sameRow = new object();
        var first = admission.Begin(sameRow);
        var read = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new Input();
        var work = admission.PrepareAsync(first, input, _ => read.Task, () => true, TestContext.Current.CancellationToken);
        var second = admission.Begin(sameRow);
        Assert.Same(accepted, admission.Accepted);
        read.SetResult(new object());
        Assert.Null(await work.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(admission.TryBeginHandoff(first));
        Assert.True(admission.TryBeginHandoff(second));
        Assert.True(admission.TryAccept(second));
        Assert.False(admission.TryReject(first, retainAccepted: false));
        Assert.Same(sameRow, admission.Accepted);
        Assert.Equal(1, input.CloseCount);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task StaleAdmissionRetiresInputWithoutCallingParser()
    {
        var admission = new MeshPreviewAdmission<object>();
        var old = admission.Begin(new object());
        var newer = Accept(admission);
        var input = new Input();
        var reads = 0;
        Assert.Null(await admission.PrepareAsync(old, input, _ =>
        {
            reads++;
            return Task.FromResult<object?>(new object());
        }, () => true, TestContext.Current.CancellationToken));
        Assert.Equal(0, reads);
        Assert.Equal(1, input.CloseCount);
        Assert.Same(newer, admission.Accepted);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task SourceCancellationDuringCleanupCannotReturnPreparedContent()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var admission = new MeshPreviewAdmission<object>();
        var accepted = Accept(admission);
        var next = admission.Begin(new object());
        var input = new Input(cancellation.CancelAsync);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => admission.PrepareAsync(next, input,
            _ => Task.FromResult<object?>(new object()), () => true, cancellation.Token));
        Assert.Equal(1, input.CloseCount);
        Assert.Same(accepted, admission.Accepted);
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task SourceIdentityChangeDuringCleanupRejectsWithoutDependingOnSelectionEvents()
    {
        var admission = new MeshPreviewAdmission<object>();
        var accepted = Accept(admission);
        var next = admission.Begin(new object());
        var originalSource = new object();
        var currentSource = originalSource;
        var input = new Input(() => { currentSource = new object(); return Task.CompletedTask; });
        Assert.Null(await admission.PrepareAsync(next, input, _ => Task.FromResult<object?>(new object()),
            () => ReferenceEquals(originalSource, currentSource), TestContext.Current.CancellationToken));
        Assert.Same(accepted, admission.Accepted);
        Assert.Equal(1, input.CloseCount);
        admission.Clear();
        Assert.Null(admission.Accepted);
        Assert.False(admission.TryAccept(next));
    }

    [Fact]
    [SuppressMessage("Reliability", "CA2000", Justification = InputOwnership)]
    public async Task ExplicitSourceResetImmediatelyWithdrawsChoiceWhileDelayedPreparationDrains()
    {
        var admission = new MeshPreviewAdmission<object>();
        _ = Accept(admission);
        var next = admission.Begin(new object());
        var read = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new Input();
        var work = admission.PrepareAsync(next, input, _ => read.Task, () => true,
            TestContext.Current.CancellationToken);
        admission.Clear();
        Assert.Null(admission.Accepted);
        Assert.False(work.IsCompleted);
        var newer = Accept(admission);
        read.SetResult(new object());
        Assert.Null(await work.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(admission.TryBeginHandoff(next));
        Assert.Same(newer, admission.Accepted);
        Assert.Equal(1, input.CloseCount);
    }

    [Fact]
    public void FailedViewerHandoffDoesNotRetainOldOrCandidateExportChoice()
    {
        var admission = new MeshPreviewAdmission<object>();
        _ = Accept(admission);
        var next = admission.Begin(new object());
        Assert.True(admission.TryBeginHandoff(next));
        Assert.True(admission.TryReject(next, retainAccepted: false));
        Assert.Null(admission.Accepted);
        Assert.False(admission.TryAccept(next));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationCompletionRevokesCallbackCancellationAndFinallyFailure(bool failInFinally)
    {
        var admission = new MeshPreviewAdmission<object>();
        var current = admission.Begin(new object());
        Exception failure = failInFinally ? new IOException("Final UI cleanup failed.") : new OperationCanceledException();
        Action failingUiCallback = () => throw failure;
        var published = false;
        var error = await Record.ExceptionAsync(() => MeshPreviewPublication.CompleteAsync(PublishAsync,
            () => admission.IsCurrent(current), () =>
            {
                published = false;
                Assert.True(admission.TryBeginHandoff(current));
            }));

        Assert.Same(failure, error);
        Assert.False(published);
        Assert.Null(admission.Accepted);
        Assert.False(admission.TryAccept(current));

        async Task<bool> PublishAsync()
        {
            try
            {
                published = true;
                Assert.True(admission.TryAccept(current));
                await Task.Yield();
                if (!failInFinally)
                {
                    failingUiCallback();
                }
                return true;
            }
            finally
            {
                if (failInFinally)
                {
                    failingUiCallback();
                }
            }
        }
    }

    [Fact]
    public async Task StalePublicationCompletionCannotRevokeNewerAcceptedChoice()
    {
        var admission = new MeshPreviewAdmission<object>();
        var current = admission.Begin(new object());
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new IOException("Old publication failed late.");
        var revocations = 0;
        var work = MeshPreviewPublication.CompleteAsync<bool>(async () =>
        {
            Assert.True(admission.TryAccept(current));
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            throw failure;
        }, () => admission.IsCurrent(current), () =>
        {
            revocations++;
            admission.TryBeginHandoff(current);
        });
        var newer = Accept(admission);
        release.SetResult();
        var error = await Assert.ThrowsAsync<IOException>(() => work);

        Assert.Same(failure, error);
        Assert.Equal(0, revocations);
        Assert.Same(newer, admission.Accepted);
    }

    [Fact]
    public async Task PublicationAndRevocationFailuresPreserveBothCausesAfterWithdrawingChoice()
    {
        var admission = new MeshPreviewAdmission<object>();
        var current = admission.Begin(new object());
        var publicationFailure = new OperationCanceledException("Publication callback canceled.");
        var revocationFailure = new IOException("Choice notification failed.");
        var error = await Assert.ThrowsAsync<AggregateException>(() => MeshPreviewPublication.CompleteAsync<bool>(() =>
        {
            Assert.True(admission.TryAccept(current));
            return Task.FromException<bool>(publicationFailure);
        }, () => admission.IsCurrent(current), () =>
        {
            Assert.True(admission.TryBeginHandoff(current));
            throw revocationFailure;
        }));

        Assert.Collection(error.InnerExceptions,
            first => Assert.Same(publicationFailure, first), second => Assert.Same(revocationFailure, second));
        Assert.Null(admission.Accepted);
    }

    /// <summary>Publishes an actual prior choice through the production admission owner.</summary>
    private static object Accept(MeshPreviewAdmission<object> admission)
    {
        var choice = new object();
        Assert.True(admission.TryAccept(admission.Begin(choice)));
        return choice;
    }

    /// <summary>Controls a single owned input's retirement without copying the production admission state machine.</summary>
    private sealed class Input(Func<Task>? close = null) : IAsyncDisposable
    {
        internal int CloseCount { get; private set; }

        public ValueTask DisposeAsync()
        {
            CloseCount++;
            return new ValueTask(close?.Invoke() ?? Task.CompletedTask);
        }
    }
}
