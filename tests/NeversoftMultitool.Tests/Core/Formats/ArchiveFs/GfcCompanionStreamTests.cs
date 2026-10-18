using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;
using Fixture = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedGobCapturedInputFixture;
using ObservedInput = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedJarCapturedInputTests.ObservedInput;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises original GFC companion streams, complete capture and ordered failed-admission retirement.</summary>
public sealed class GfcCompanionStreamTests
{
    /// <summary>Records the unsuccessful and successful explicit attempts at the same retained prerequisite.</summary>
    private static readonly string[] ExpectedPrerequisiteOrder = ["companion prerequisite", "companion prerequisite"];

    /// <summary>Both originals close before publication, and metadata uses captured bytes after original storage changes.</summary>
    [Fact]
    public void CompleteCompanionCaptureRetiresOriginalBeforeMetadata()
    {
        var (gfc, gob, expected) = Fixture.Pair();
        var selected = Fixture.Entry("main.gob", gob.Length);
        var companion = Fixture.Entry("main.gfc", gfc.Length);
        using var primary = new ObservedInput(gob);
        using var index = new ObservedInput(gfc) { AfterClose = () => Array.Clear(gfc) };
        using var parent = new Fixture.Parent([selected, companion], entry =>
        {
            Assert.Same(selected, entry);
            return primary;
        }, entry =>
        {
            Assert.Same(companion, entry);
            Assert.Equal(gob.Length, primary.BytesRead);
            Assert.Equal(1, primary.ReleaseAttempts);
            Assert.False(primary.CanRead);
            return index;
        });

        using var child = parent.TryOpenNested(selected, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Equal(gfc.Length, index.BytesRead);
        Assert.Equal(1, index.ReleaseAttempts);
        Assert.False(index.CanRead);
        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(1, parent.CompanionOpenCalls);
        Assert.Equal(0, parent.ReadCalls);
        Assert.False(parent.WasDisposed);
        Assert.InRange(index.MaximumRequest, 1, 64 * 1024);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], child.ReadEntry(child.Entries[i]));
        }
    }

    /// <summary>Malformed companion metadata is declined only after its entire original has been captured and closed.</summary>
    /// <param name="kind">A bad signature, invalid terminal link or extra byte after the exact table extent.</param>
    [Theory]
    [InlineData("signature")]
    [InlineData("cycle")]
    [InlineData("trailing")]
    public void MalformedCompanionStillReceivesCompleteAdmission(string kind)
    {
        var (gfc, gob, _) = Fixture.Pair();
        if (kind == "signature")
        {
            gfc[0] ^= 0x80;
        }
        else if (kind == "cycle")
        {
            BinaryPrimitives.WriteUInt16BigEndian(gfc.AsSpan(26), 0);
        }
        else
        {
            gfc = [.. gfc, 0xA7];
        }
        var selected = Fixture.Entry("main.gob", gob.Length);
        using var primary = new ObservedInput(gob);
        using var index = new ObservedInput(gfc);
        using var parent = new Fixture.Parent([selected, Fixture.Entry("main.gfc", gfc.Length)],
            _ => primary, _ => index);

        Assert.Null(parent.TryOpenNested(selected, TestContext.Current.CancellationToken));

        Assert.Equal(gfc.Length, index.BytesRead);
        Assert.Equal(1, index.ReleaseAttempts);
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.False(index.CanRead);
        Assert.False(primary.CanRead);
        Assert.Equal(0, parent.ReadCalls);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Original companion I/O stays primary, including when its independent source-close failure requires retry.</summary>
    /// <param name="failClose">Whether the companion refuses its first close.</param>
    /// <returns>Explicit retirement of the same retained companion owner when needed.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanionReadFailurePreservesIdentityAndRetirement(bool failClose)
    {
        var (gfc, gob, _) = Fixture.Pair();
        var original = new IOException("The last GFC table bytes are unreadable.");
        using var primary = new ObservedInput(gob);
        using var index = new ObservedInput(gfc)
        {
            ReadFailure = original, FailureOffset = 83, CloseFailures = failClose ? 1 : 0
        };
        var selected = Fixture.Entry("main.gob", gob.Length);
        using var parent = new Fixture.Parent([selected, Fixture.Entry("main.gfc", gfc.Length)],
            _ => primary, _ => index);

        Assert.Same(original, Assert.Throws<IOException>(() =>
            GobArchiveFileSystem.OpenNested(parent, selected, TestContext.Current.CancellationToken)));

        Assert.InRange(index.BytesRead, 83, gfc.Length - 1);
        Assert.Equal(1, index.ReleaseAttempts);
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(0, parent.ReadCalls);
        Assert.False(parent.WasDisposed);
        if (failClose)
        {
            var owner = Assert.IsAssignableFrom<IAsyncDisposable>(original.Data[StreamingMediaProcess.RetirementDataKey]);
            try
            {
                Assert.Same(index.CloseFailure, original.Data["GobArchiveFileSystem.CompanionRetirement"]);
                Assert.True(index.CanRead);
            }
            finally
            {
                await owner.DisposeAsync();
            }
        }
        else
        {
            Assert.Null(original.Data[StreamingMediaProcess.RetirementDataKey]);
        }
        Assert.Equal(failClose ? 2 : 1, index.ReleaseAttempts);
        Assert.False(index.CanRead);
        Assert.Equal(1, primary.ReleaseAttempts);
    }

    /// <summary>Cancellation during capture or immediately after original close prevents metadata and keeps the caller token.</summary>
    /// <param name="afterClose">Whether cancellation occurs after complete capture and original retirement.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompanionCancellationRetiresOriginalsAndKeepsToken(bool afterClose)
    {
        var (gfc, gob, _) = Fixture.Pair();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var primary = new ObservedInput(gob);
        using var index = new ObservedInput(gfc)
        {
            AfterRead = afterClose ? null : cancellation.Cancel,
            AfterClose = afterClose ? cancellation.Cancel : null
        };
        var selected = Fixture.Entry("main.gob", gob.Length);
        using var parent = new Fixture.Parent([selected, Fixture.Entry("main.gfc", gfc.Length)],
            _ => primary, _ => index);

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(selected, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(gob.Length, primary.BytesRead);
        if (afterClose)
        {
            Assert.Equal(gfc.Length, index.BytesRead);
        }
        else
        {
            Assert.InRange(index.BytesRead, 1, gfc.Length - 1);
        }
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(1, index.ReleaseAttempts);
        Assert.False(primary.CanRead);
        Assert.False(index.CanRead);
        Assert.Equal(0, parent.ReadCalls);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Companion close failure wins before parsing either valid or malformed metadata and remains explicitly retryable.</summary>
    /// <param name="malformed">Whether the fully read companion also contains an invalid signature.</param>
    /// <returns>One explicit retry of the retained companion and primary-capture lifetime.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanionCloseFailurePrecedesMetadataAndRetainsOwner(bool malformed)
    {
        var (gfc, gob, _) = Fixture.Pair();
        if (malformed)
        {
            gfc[0] ^= 0x80;
        }
        using var primary = new ObservedInput(gob);
        using var index = new ObservedInput(gfc) { CloseFailures = 1 };
        var selected = Fixture.Entry("main.gob", gob.Length);
        using var parent = new Fixture.Parent([selected, Fixture.Entry("main.gfc", gfc.Length)],
            _ => primary, _ => index);

        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(selected, TestContext.Current.CancellationToken));
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        try
        {
            Assert.Same(index.CloseFailure, failure);
            Assert.Equal(gfc.Length, index.BytesRead);
            Assert.Equal(1, index.ReleaseAttempts);
            Assert.Equal(1, primary.ReleaseAttempts);
            Assert.True(index.CanRead);
            Assert.False(parent.WasDisposed);
            Assert.Equal(0, parent.ReadCalls);
        }
        finally
        {
            await owner.DisposeAsync();
        }
        Assert.Equal(2, index.ReleaseAttempts);
        Assert.False(index.CanRead);
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>A marked companion-open prerequisite is never auto-retried and remains ahead of failed child admission ownership.</summary>
    /// <returns>A failed explicit prerequisite attempt followed by a successful retry of its retained owner.</returns>
    [Fact]
    public async Task MarkedCompanionOpenFailureRetainsPrerequisiteForExplicitRetry()
    {
        var (gfc, gob, _) = Fixture.Pair();
        var order = new List<string>();
        var pending = new AssetInputRetirementFixture("companion prerequisite", order, failures: 1);
        var originalOwner = new MediaInputOwner(new ExploreArchiveOwner(pending));
        var failure = new IOException("Companion open retained an unfinished prerequisite.");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = originalOwner;
        using var primary = new ObservedInput(gob);
        var selected = Fixture.Entry("main.gob", gob.Length);
        using var parent = new Fixture.Parent([selected, Fixture.Entry("main.gfc", gfc.Length)],
            _ => primary, _ => throw failure);

        Assert.Same(failure, Assert.Throws<IOException>(() => parent.TryOpenNested(selected, TestContext.Current.CancellationToken)));
        var retained = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        try
        {
            Assert.Equal(0, pending.Attempts);
            Assert.Equal(1, primary.ReleaseAttempts);
            Assert.Equal(1, parent.CompanionOpenCalls);
            Assert.Equal(0, parent.ReadCalls);
            Assert.False(parent.WasDisposed);
            var closeFailure = await Assert.ThrowsAsync<IOException>(async () =>
            {
                await retained.DisposeAsync();
            });
            Assert.Same(pending.Failure, closeFailure);
            Assert.Equal(1, pending.Attempts);
            Assert.Equal(1, primary.ReleaseAttempts);
            Assert.False(parent.WasDisposed);
        }
        finally
        {
            await retained.DisposeAsync();
        }
        Assert.Equal(2, pending.Attempts);
        Assert.Equal(1, pending.SuccessfulDisposals);
        Assert.Equal(ExpectedPrerequisiteOrder, order);
        Assert.False(parent.WasDisposed);
    }
}
