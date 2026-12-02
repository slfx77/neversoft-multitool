using System.CommandLine;
using System.CommandLine.Invocation;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Operations;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks original mesh-export failures and command-local retirement without launching writers or redirecting Console.</summary>
public sealed class MeshExportCliRetirementTests
{
    /// <summary>A normal retirement preserves the original writer failure after releasing its actual prerequisite once.</summary>
    [Fact]
    public void ExecutionPreservesPrimaryFailureAfterNormalInputRetirement()
    {
        var input = new BlendModelExporterRetirementTestOwner(() => ValueTask.CompletedTask);
        var expected = new IOException("Original mesh writer failure.");
        expected.Data[StreamingMediaProcess.RetirementDataKey] = input;

        var failure = Assert.Throws<IOException>(() =>
            MeshExportCliOptions.ExecuteWithInputRetirement<int>(() => throw expected));

        Assert.Same(expected, failure);
        Assert.Equal((1, 1), (input.Attempts, input.Completed));
        Assert.Null(failure.Data[MeshExportCliOptions.PendingRetirementDataKey]);
    }

    /// <summary>A retained command retries its failed input before another action and stops invoking completed cleanup owners.</summary>
    /// <param name="audio">Whether the original command retains an audio input instead of a mesh input.</param>
    /// <returns>Completion after the blocked retry, successful explicit retry and subsequent normal command invocation.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommandRetainsFailedOwnerAndRetriesBeforeAdmittingNextExport(bool audio)
    {
        var key = audio ? AudioCommand.PendingRetirementDataKey : MeshExportCliOptions.PendingRetirementDataKey;
        var permitRetirement = false;
        var cleanup = new IOException("The original helper is still retiring.");
        var input = new BlendModelExporterRetirementTestOwner(() =>
        {
            if (!permitRetirement)
            {
                throw cleanup;
            }
            return ValueTask.CompletedTask;
        });
        var primary = new IOException("Original failed export.");
        primary.Data[StreamingMediaProcess.RetirementDataKey] = input;
        var actions = 0;
        var command = new Command("retirement");
        command.SetAction((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            actions++;
            int Convert() => actions == 1 ? throw primary : 31;
            return Task.FromResult(audio
                ? AudioCommand.ExecuteWithInputRetirement(Convert)
                : MeshExportCliOptions.ExecuteWithInputRetirement(Convert));
        });
        MeshExportCliOptions.RetainPendingRetirements(command);
        var parsed = command.Parse([]);
        Assert.Empty(parsed.Errors);
        var action = Assert.IsAssignableFrom<AsynchronousCommandLineAction>(command.Action);
        try
        {
            var first = await Assert.ThrowsAsync<IOException>(() =>
                action.InvokeAsync(parsed, TestContext.Current.CancellationToken));
            Assert.Same(primary, first);
            Assert.IsAssignableFrom<IAsyncDisposable>(first.Data[key]);
            Assert.Equal((1, 0, 1), (input.Attempts, input.Completed, actions));

            var blocked = await Assert.ThrowsAsync<IOException>(() =>
                action.InvokeAsync(parsed, TestContext.Current.CancellationToken));
            Assert.Same(cleanup, blocked);
            Assert.Equal((2, 0, 1), (input.Attempts, input.Completed, actions));

            permitRetirement = true;
            Assert.Equal(31, await action.InvokeAsync(parsed, TestContext.Current.CancellationToken));
            Assert.Equal((3, 1, 2), (input.Attempts, input.Completed, actions));
            Assert.Equal(31, await action.InvokeAsync(parsed, TestContext.Current.CancellationToken));
            Assert.Equal((3, 1, 3), (input.Attempts, input.Completed, actions));
        }
        finally
        {
            permitRetirement = true;
            if (primary.Data[key] is IAsyncDisposable retained)
            {
                await retained.DisposeAsync();
            }
        }
    }

    /// <summary>The existing root action boundary retains a failed text stage before ordinary command normalization and retries before any new action.</summary>
    /// <param name="aggregate">Whether Shared's complete failure is an aggregate rather than the original I/O error alone.</param>
    /// <returns>Completion after a failed retry, normal retry and later action preserve the original command result.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommandRetainsTextOutputAndRetriesBeforeAdmittingNextAction(bool aggregate)
    {
        var permitRetirement = false;
        var cleanup = new IOException("The original text stage is still retiring.");
        var output = new BlendModelExporterRetirementTestOwner(() =>
        {
            if (!permitRetirement)
            {
                throw cleanup;
            }
            return ValueTask.CompletedTask;
        });
        var original = new IOException("Original failed text publication.");
        original.Data[StagedStreamExport.OutputRetirementDataKey] = output;
        Exception primary = aggregate ? new AggregateException("Complete stage failure.", original) : original;
        var actions = 0;
        var command = new Command("text-retirement");
        command.SetAction((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            actions++;
            if (actions == 1)
            {
                TransactionalOutputFile.ExecuteTextOutputWithRetirement(() => Task.FromException(primary));
            }
            return Task.FromResult(17);
        });
        MeshExportCliOptions.RetainPendingRetirements(command);
        var parsed = command.Parse([]);
        Assert.Empty(parsed.Errors);
        var action = Assert.IsAssignableFrom<AsynchronousCommandLineAction>(command.Action);
        try
        {
            var first = await Assert.ThrowsAnyAsync<Exception>(() =>
                action.InvokeAsync(parsed, TestContext.Current.CancellationToken));
            Assert.Same(primary, first);
            Assert.NotNull(TransactionalOutputFile.GetPendingTextRetirement(first));
            Assert.Equal((1, 0, 1), (output.Attempts, output.Completed, actions));

            var blocked = await Assert.ThrowsAsync<IOException>(() =>
                action.InvokeAsync(parsed, TestContext.Current.CancellationToken));
            Assert.Same(cleanup, blocked);
            Assert.Equal((2, 0, 1), (output.Attempts, output.Completed, actions));

            permitRetirement = true;
            Assert.Equal(17, await action.InvokeAsync(parsed, TestContext.Current.CancellationToken));
            Assert.Equal((3, 1, 2), (output.Attempts, output.Completed, actions));
            Assert.Equal(17, await action.InvokeAsync(parsed, TestContext.Current.CancellationToken));
            Assert.Equal((3, 1, 3), (output.Attempts, output.Completed, actions));
        }
        finally
        {
            permitRetirement = true;
            if (TransactionalOutputFile.GetPendingTextRetirement(primary) is { } pending)
            {
                await pending.DisposeAsync();
            }
        }
    }

    /// <summary>Pre-cancellation preserves the original token before the retained command admits its underlying export action.</summary>
    /// <returns>Completion after verifying that no export callback ran.</returns>
    [Fact]
    public async Task CommandPreCancellationDoesNotAdmitExportAction()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var actions = 0;
        var command = new Command("retirement");
        command.SetAction((_, _) =>
        {
            actions++;
            return Task.FromResult(9);
        });
        MeshExportCliOptions.RetainPendingRetirements(command);
        var parsed = command.Parse([]);
        var action = Assert.IsAssignableFrom<AsynchronousCommandLineAction>(command.Action);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            action.InvokeAsync(parsed, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, actions);
    }
}
