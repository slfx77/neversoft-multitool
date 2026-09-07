using NeversoftMultitool.Core;

namespace NeversoftMultitool.Tests.Core;

public sealed class OperationCoordinatorTests
{
    [Fact]
    public void ReplacementRejectsLatePredecessorProgressStatusAndEnd()
    {
        using var coordinator = new OperationCoordinator();
        var mutations = new List<string>();
        var first = coordinator.Begin();

        Assert.True(first.TryApply(() => mutations.Add("A start")));

        var replacement = coordinator.Begin();

        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(first.TryApply(() => mutations.Add("A late progress")));
        Assert.False(first.TryApply(() => mutations.Add("A late status")));
        Assert.False(first.Complete(() => mutations.Add("A late end")));

        Assert.True(replacement.TryApply(() => mutations.Add("B progress")));
        Assert.True(replacement.Complete(() => mutations.Add("B end")));
        Assert.Equal(["A start", "B progress", "B end"], mutations);
    }

    [Fact]
    public void SupersededOperationCanStillReadAndRegisterItsTokenUntilCompletion()
    {
        using var coordinator = new OperationCoordinator();
        var first = coordinator.Begin();
        var replacement = coordinator.Begin();

        CancellationToken lateToken = default;
        var accessException = Record.Exception(() => lateToken = first.Token);

        Assert.Null(accessException);
        Assert.True(lateToken.IsCancellationRequested);

        var callbackCount = 0;
        var registrationException = Record.Exception(() =>
        {
            using var registration = lateToken.Register(() => callbackCount++);
        });

        Assert.Null(registrationException);
        Assert.Equal(1, callbackCount);
        Assert.False(first.Complete());
        Assert.Throws<ObjectDisposedException>(() => _ = first.Token);
        Assert.True(replacement.Complete());
    }

    [Fact]
    public void CompletedLatestOperationRejectsQueuedMutation()
    {
        using var coordinator = new OperationCoordinator();
        var mutations = new List<string>();
        var operation = coordinator.Begin();

        Assert.True(operation.Complete(() => mutations.Add("end")));
        Assert.False(operation.TryApply(() => mutations.Add("late progress")));
        Assert.False(operation.TryApply(() => mutations.Add("late status")));
        Assert.Equal(["end"], mutations);
    }

    [Fact]
    public void CancelCurrentTargetsOnlyNewestActiveOperation()
    {
        using var coordinator = new OperationCoordinator();
        var firstCancellationCount = 0;
        var replacementCancellationCount = 0;
        var first = coordinator.Begin();
        using var firstRegistration = first.Token.Register(() => firstCancellationCount++);
        var replacement = coordinator.Begin();
        using var replacementRegistration = replacement.Token.Register(
            () => replacementCancellationCount++);

        var cancelled = coordinator.CancelCurrent();

        Assert.Same(replacement, cancelled);
        Assert.Equal(1, firstCancellationCount);
        Assert.Equal(1, replacementCancellationCount);
        Assert.True(first.Token.IsCancellationRequested);
        Assert.True(replacement.Token.IsCancellationRequested);
        Assert.False(first.Complete());
        Assert.True(replacement.Complete());
    }

    [Fact]
    public void AcceptedCancellationIntentBlocksSuccessfulTerminalMutation()
    {
        using var coordinator = new OperationCoordinator();
        var operation = coordinator.Begin();
        var mutations = new List<string>();

        Assert.True(operation.TryApplyUnlessCancellationRequested(
            () => mutations.Add("before cancel")));
        Assert.Same(operation, coordinator.CancelCurrent());
        Assert.True(operation.CancellationRequested);
        Assert.False(operation.TryApplyUnlessCancellationRequested(
            () => mutations.Add("success after cancel")));
        Assert.True(operation.TryApply(() => mutations.Add("cancel status")));

        Assert.Equal(["before cancel", "cancel status"], mutations);
        Assert.True(operation.Complete());
    }
}
