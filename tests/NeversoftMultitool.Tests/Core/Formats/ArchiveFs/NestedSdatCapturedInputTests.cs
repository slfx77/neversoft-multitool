// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Nds;
using NeversoftMultitool.Tests.Core.Formats.Nds;
using Slfx77.Multitool.Media.Processes;
using StreamingParent = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedJarCapturedInputTests.StreamingParent;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises existing nested SDAT admission without permitting a complete-container parent array read.</summary>
public sealed class NestedSdatCapturedInputTests
{
    private static readonly byte[] SmallPayload = [3, 17, 29, 41, 53, 67];

    /// <summary>Full bounded source capture retains duplicate member order, exact parent occurrence and byte-array compatibility after parent retirement.</summary>
    [Fact]
    public void ExactOccurrenceUsesBoundedCaptureAndPreservesDuplicateCatalog()
    {
        var raw = NestedPkrCapturedInputFixture.Payload(80 * 1024 + 19);
        var fixture = SdatRetainedFixture.Create([raw, SmallPayload], [(7, 0, "same"), (7, 1, "same")]);
        var legacy = SdatArchive.BuildFileList(fixture.Bytes);
        using var input = new NestedPkrCapturedInputStream(fixture.Bytes);
        var first = Entry(fixture.Bytes.Length);
        var selected = Entry(fixture.Bytes.Length);
        selected.Offset = 17;
        using var parent = new StreamingParent([first, selected], entry =>
        {
            Assert.Same(selected, entry);
            return input;
        });

        using var child = parent.TryOpenNested(selected, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Equal(ArchiveAssetType.Sdat, child.Type);
        Assert.Same(parent, child.Parent);
        Assert.Equal(parent.NestingDepth + 1, child.NestingDepth);
        Assert.Equal(parent.ContainerPath, child.ContainerPath);
        Assert.Equal($"{parent.DisplayPath}::{selected.FullName}", child.DisplayPath);
        Assert.Equal(TestContext.Current.CancellationToken, parent.LastOpenToken);
        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(fixture.Bytes.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
        Assert.Equal(legacy.Select(entry => (entry.FullName, entry.Offset, entry.Size)),
            child.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size)));
        Assert.Equal(2, child.Entries.Count);
        Assert.Equal("strm/same.bin", child.Entries[0].FullName);
        Assert.Equal(fixture.MemberOffsets[0], child.Entries[0].Offset);
        var duplicates = child.FindAllByName("same.bin");
        Assert.Equal(2, duplicates.Count);
        Assert.Same(child.Entries[0], duplicates[0]);
        Assert.Same(child.Entries[1], duplicates[1]);
        Assert.Same(child.Entries[0], child.FindByPath("strm/same.bin"));

        fixture.Bytes.AsSpan().Clear();
        parent.Dispose();
        Assert.Equal(raw, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SmallPayload, child.ReadEntry(child.Entries[1]));
    }

    /// <summary>Independent requested-member captures survive both admission cancellation and parent/child retirement without shared positions.</summary>
    /// <returns>Completion after both independent cursor lifetimes and a later read cancellation are checked.</returns>
    [Fact]
    public async Task CapturedMemberCursorsSurviveArchiveOwnersAndUseTheirOwnTokens()
    {
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var memberAdmission = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var fixture = SdatRetainedFixture.Create([SmallPayload]);
        using var input = new NestedPkrCapturedInputStream(fixture.Bytes);
        var entry = Entry(fixture.Bytes.Length);
        using var parent = new StreamingParent([entry], _ => input);
        using var child = parent.TryOpenNested(entry, admission.Token);
        Assert.NotNull(child);
        await admission.CancelAsync();
        var member = Assert.Single(child.Entries);
        using var first = child.OpenRead(member, memberAdmission.Token);
        using var second = child.OpenRead(member, TestContext.Current.CancellationToken);
        await memberAdmission.CancelAsync();
        Assert.Equal(SmallPayload[0], first.ReadByte());
        Assert.Equal(0, second.Position);

        child.Dispose();
        parent.Dispose();
        fixture.Bytes.AsSpan().Clear();
        var remaining = new byte[SmallPayload.Length - 1];
        await first.ReadExactlyAsync(remaining, TestContext.Current.CancellationToken);
        Assert.Equal(SmallPayload[1..], remaining);
        var complete = new byte[SmallPayload.Length];
        await second.ReadExactlyAsync(complete, TestContext.Current.CancellationToken);
        Assert.Equal(SmallPayload, complete);
        Assert.False(first.CanWrite);
        Assert.False(second.CanWrite);
        var position = second.Position;
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            second.ReadExactlyAsync(new byte[1], memberAdmission.Token).AsTask());
        Assert.Equal(memberAdmission.Token, failure.CancellationToken);
        Assert.Equal(position, second.Position);
    }

    /// <summary>Invalid headers and valid empty catalogs retain the existing null result only after full original capture and close.</summary>
    /// <param name="kind">The independently malformed header field or the empty FAT case.</param>
    [Theory]
    [InlineData("magic")]
    [InlineData("extent")]
    [InlineData("empty")]
    public void RejectedSdatRetiresCompleteOriginalCursor(string kind)
    {
        var fixture = SdatRetainedFixture.Create(kind == "empty" ? [] : [SmallPayload]);
        if (kind == "magic")
        {
            fixture.Bytes[0] ^= 0xFF;
        }
        else if (kind == "extent")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(fixture.Bytes.AsSpan(8), checked((uint)fixture.Bytes.Length + 1));
        }
        using var input = new NestedPkrCapturedInputStream(fixture.Bytes);
        var entry = Entry(fixture.Bytes.Length);
        using var parent = new StreamingParent([entry], _ => input);

        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));

        Assert.Equal(fixture.Bytes.Length, input.BytesRead);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Capture cancellation keeps the original token and any failed original-cursor close remains explicitly retryable.</summary>
    /// <param name="failClose">Whether cancellation also encounters the original cursor's first close failure.</param>
    /// <returns>Completion after a pending original input is explicitly retired when required.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledCaptureNeverPublishesAndRetainsFailedCursor(bool failClose)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var fixture = SdatRetainedFixture.Create([NestedPkrCapturedInputFixture.Payload(80 * 1024)]);
        using var input = new NestedPkrCapturedInputStream(fixture.Bytes)
        {
            AfterRead = cancellation.Cancel,
            CloseFailures = failClose ? 1 : 0
        };
        var entry = Entry(fixture.Bytes.Length);
        using var parent = new StreamingParent([entry], _ => input);
        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(entry, cancellation.Token));
        try
        {
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.InRange(input.BytesRead, 1, fixture.Bytes.Length - 1);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.Equal(failClose, input.CanRead);
            Assert.False(parent.WasDisposed);
            if (failClose)
            {
                Assert.Same(input.CloseFailure,
                    failure.Data["CapturedArchiveFileSystem.NestedSdatInput.DiscoveryCleanupFailure"]);
            }
        }
        finally
        {
            if (failClose)
            {
                await RetireFailureAsync(failure);
            }
        }
        Assert.Equal(failClose ? 2 : 1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
    }

    /// <summary>Complete encoded capture cannot publish a child before its exact original cursor closes successfully.</summary>
    /// <returns>Completion after one explicit retry of the original close failure, without another decode or cursor open.</returns>
    [Fact]
    public async Task CompletedCaptureRetainsExactOriginalCloseFailureUntilRetry()
    {
        var fixture = SdatRetainedFixture.Create([SmallPayload]);
        using var input = new NestedPkrCapturedInputStream(fixture.Bytes) { CloseFailures = 1 };
        var entry = Entry(fixture.Bytes.Length);
        using var parent = new StreamingParent([entry], _ => input);
        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        try
        {
            Assert.Same(input.CloseFailure, failure);
            Assert.Equal(fixture.Bytes.Length, input.BytesRead);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.True(input.CanRead);
            Assert.False(parent.WasDisposed);
        }
        finally
        {
            await RetireFailureAsync(failure);
        }
        Assert.Equal(2, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.Equal(1, parent.OpenCalls);
    }

    /// <summary>Creates an exact nested SDAT occurrence without relying on a basename lookup.</summary>
    /// <param name="size">The original decoded container extent.</param>
    /// <returns>The directory-qualified occurrence used by the existing nesting dispatcher.</returns>
    private static ArchiveEntry Entry(long size) => new() { Name = "child.sdat", Directory = "sound", Size = size };

    /// <summary>Consumes one fresh retirement attempt from the existing marked ordered owner.</summary>
    /// <param name="failure">The original exception carrying its captured-input prerequisites.</param>
    /// <returns>Completion of one explicit source/snapshot retirement attempt.</returns>
    private static async Task RetireFailureAsync(Exception failure)
    {
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await owner.DisposeAsync();
    }
}
