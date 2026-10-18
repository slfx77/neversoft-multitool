using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using Fixture = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedGobCapturedInputFixture;
using ObservedInput = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedJarCapturedInputTests.ObservedInput;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises nested GOB admission through original cursors, companion identity and retryable capture ownership.</summary>
public sealed class NestedGobCapturedInputTests
{
    /// <summary>Selected occurrence, first same-directory companion, mixed chunks and independent snapshot lifetime stay intact.</summary>
    [Fact]
    public void SelectedOccurrenceMatchesLegacyAndOutlivesParentBytes()
    {
        var token = TestContext.Current.CancellationToken;
        var (gfc, gob, expected) = Fixture.Pair();
        var selected = Fixture.Entry("main.gob", gob.Length);
        var duplicate = Fixture.Entry("main.gob", gob.Length);
        duplicate.Offset = 1;
        var index = Fixture.Entry("main.gfc", gfc.Length);
        var repeatedIndex = Fixture.Entry("main.gfc", gfc.Length);
        var outsideIndex = Fixture.Entry("main.gfc", gfc.Length);
        outsideIndex.Directory = "other";
        using var input = new ObservedInput(gob);
        using var indexInput = new ObservedInput(gfc);
        using var parent = new Fixture.Parent([duplicate, selected, outsideIndex, index, repeatedIndex], entry =>
        {
            Assert.Same(selected, entry);
            return input;
        }, entry =>
        {
            Assert.Same(index, entry);
            Assert.Equal(gob.Length, input.BytesRead);
            return indexInput;
        });
        using var legacy = GobArchiveFileSystem.Open(gob, gfc, "legacy.gob", "cart.nds", 1, null);

        using var child = parent.TryOpenNested(selected, token);

        Assert.NotNull(child);
        Assert.Same(parent, child.Parent);
        Assert.Equal(1, child.NestingDepth);
        Assert.Equal(parent.ContainerPath, child.ContainerPath);
        Assert.Equal($"{parent.DisplayPath}::{selected.FullName}", child.DisplayPath);
        Assert.Equal(token, parent.LastOpenToken);
        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(1, parent.CompanionOpenCalls);
        Assert.Equal(0, parent.ReadCalls);
        Assert.Equal(gfc.Length, indexInput.BytesRead);
        Assert.Equal(1, indexInput.ReleaseAttempts);
        Assert.False(indexInput.CanRead);
        Assert.Equal(gob.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(parent.WasDisposed);
        Assert.Equal(legacy.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size)),
            child.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size)));
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], legacy.ReadEntry(legacy.Entries[i]));
            Assert.Same(child.Entries[i], child.FindByPath(child.Entries[i].FullName));
            Assert.Same(child.Entries[i], child.FindByName(child.Entries[i].Name));
        }

        parent.Dispose();
        Array.Clear(gob);
        Array.Clear(gfc);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], child.ReadEntry(child.Entries[i]));
        }
        using var cursor = child.OpenRead(child.Entries[1], token);
        child.Dispose();
        var actual = new byte[expected[1].Length];
        cursor.ReadExactly(actual);
        Assert.Equal(expected[1], actual);
        Assert.Equal(-1, cursor.ReadByte());
    }

    /// <summary>Companion gates preserve null admission only after the original primary has been captured completely.</summary>
    /// <param name="kind">Missing, too-small or mismatched same-directory index.</param>
    [Theory]
    [InlineData("missing")]
    [InlineData("small")]
    [InlineData("mismatch")]
    public void CompanionRejectionPreservesCompletePrimaryCapture(string kind)
    {
        var (gfc, gob, _) = Fixture.Pair();
        var selected = Fixture.Entry("main.gob", gob.Length);
        var index = Fixture.Entry("main.gfc", kind == "small" ? 32 : gfc.Length);
        if (kind == "missing")
        {
            index.Directory = "other";
        }
        if (kind == "mismatch")
        {
            BinaryPrimitives.WriteUInt32BigEndian(gfc.AsSpan(4), (uint)gob.Length + 1);
        }
        using var input = new ObservedInput(gob);
        using var parent = new Fixture.Parent([selected, index], _ => input, _ =>
        {
            Assert.Equal(gob.Length, input.BytesRead);
            return new ObservedInput(gfc);
        });

        Assert.Null(parent.TryOpenNested(selected, TestContext.Current.CancellationToken));

        Assert.Equal(gob.Length, input.BytesRead);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.Equal(kind == "mismatch" ? 1 : 0, parent.CompanionOpenCalls);
        Assert.Equal(0, parent.ReadCalls);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Cancellation while reading primary bytes prevents companion stream opening and preserves the caller token.</summary>
    [Fact]
    public void CanceledCaptureStopsBeforeCompanionRead()
    {
        var (gfc, gob, _) = Fixture.Pair();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var input = new ObservedInput(gob) { AfterRead = cancellation.Cancel };
        var selected = Fixture.Entry("main.gob", gob.Length);
        using var parent = new Fixture.Parent([selected, Fixture.Entry("main.gfc", gfc.Length)], _ => input, _ => new ObservedInput(gfc));

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(selected, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.InRange(input.BytesRead, 1, gob.Length - 1);
        Assert.Equal(0, parent.ReadCalls);
        Assert.Equal(0, parent.CompanionOpenCalls);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Ordinary source failure remains null, while failed retirement preserves the original failure and its exact retryable owner.</summary>
    /// <param name="failClose">Whether source retirement fails on its first attempt.</param>
    /// <returns>One explicit retry of retained failed input ownership.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceFailureRetainsPendingRetirementOnlyWhenNecessary(bool failClose)
    {
        var failure = new IOException("Original nested GOB tail is unreadable.");
        using var input = new ObservedInput(new byte[1024])
        {
            ReadFailure = failure, FailureOffset = 37, CloseFailures = failClose ? 1 : 0
        };
        var selected = Fixture.Entry("main.gob", 1024);
        using var parent = new Fixture.Parent([selected], _ => input, _ => throw new InvalidOperationException("Unexpected companion."));
        if (failClose)
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => parent.TryOpenNested(selected, TestContext.Current.CancellationToken)));
            var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            try
            {
                Assert.Equal(1, input.ReleaseAttempts);
                Assert.True(input.CanRead);
            }
            finally { await owner.DisposeAsync(); }
        }
        else
        {
            Assert.Null(parent.TryOpenNested(selected, TestContext.Current.CancellationToken));
        }
        Assert.Equal(failClose ? 2 : 1, input.ReleaseAttempts);
        Assert.Equal(0, parent.ReadCalls);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Successful capture cannot publish a child while the original cursor still refuses retirement.</summary>
    /// <returns>One explicit retry releasing that original cursor and captured input.</returns>
    [Fact]
    public async Task CompletedCaptureWithFailedCloseRetainsOwner()
    {
        var (gfc, gob, _) = Fixture.Pair();
        using var input = new ObservedInput(gob) { CloseFailures = 1 };
        var selected = Fixture.Entry("main.gob", gob.Length);
        using var parent = new Fixture.Parent([selected, Fixture.Entry("main.gfc", gfc.Length)], _ => input, _ => new ObservedInput(gfc));
        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(selected, TestContext.Current.CancellationToken));
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        try
        {
            Assert.Same(input.CloseFailure, failure);
            Assert.Equal(gob.Length, input.BytesRead);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.False(parent.WasDisposed);
        }
        finally { await owner.DisposeAsync(); }
        Assert.Equal(2, input.ReleaseAttempts);
        Assert.False(input.CanRead);
    }

    /// <summary>A marked parent-open failure cannot become a null format result or access the companion.</summary>
    /// <returns>Retirement of the exact prerequisite retained by the parent opener.</returns>
    [Fact]
    public async Task MarkedParentOpenFailurePreservesOriginalOwner()
    {
        var order = new List<string>();
        var pending = new AssetInputRetirementFixture("pending", order);
        var owner = new MediaInputOwner(new ExploreArchiveOwner(pending));
        var failure = new IOException("Parent retained an unfinished original stream.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
        var selected = Fixture.Entry("main.gob", 37);
        using var parent = new Fixture.Parent([selected], _ => throw failure,
            _ => throw new InvalidOperationException("Unexpected companion."));
        try
        {
            Assert.Same(failure, Assert.Throws<IOException>(() => parent.TryOpenNested(selected, TestContext.Current.CancellationToken)));
            Assert.Same(owner, failure.Data[StreamingMediaProcess.RetirementDataKey]);
            Assert.Equal(1, parent.OpenCalls);
            Assert.Equal(0, parent.ReadCalls);
            Assert.Equal(0, pending.Attempts);
            Assert.False(parent.WasDisposed);
        }
        finally { await owner.DisposeAsync(); }
        Assert.Equal(1, pending.SuccessfulDisposals);
    }

    /// <summary>Synchronous capture and child retirement do not require a blocked caller's context to pump.</summary>
    /// <returns>A bounded wait for the isolated context thread.</returns>
    [Fact]
    public async Task SynchronousAdmissionAndRetirementAvoidCapturedContext()
    {
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (gfc, gob, expected) = Fixture.Pair();
        var token = TestContext.Current.CancellationToken;
        var worker = new Thread(() =>
        {
            var context = new Fixture.NonPumpingContext();
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                using var input = new ObservedInput(gob);
                var selected = Fixture.Entry("main.gob", gob.Length);
                using var parent = new Fixture.Parent([selected, Fixture.Entry("main.gfc", gfc.Length)], _ => input, _ => new ObservedInput(gfc));
                using (var child = parent.TryOpenNested(selected, token))
                {
                    Assert.NotNull(child);
                    Assert.Equal(expected[1], child.ReadEntry(child.Entries[1]));
                }
                completion.SetResult(context.Posts);
            }
            catch (Exception error) { completion.SetException(error); }
            finally { SynchronizationContext.SetSynchronizationContext(null); }
        }) { IsBackground = true };
        worker.UnsafeStart();
        Assert.Equal(0, await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), token));
    }
}
