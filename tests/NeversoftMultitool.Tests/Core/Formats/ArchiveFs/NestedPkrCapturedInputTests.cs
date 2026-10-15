// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Media.Processes;
using Fixture = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedPkrCapturedInputFixture;
using StreamingParent = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedJarCapturedInputTests.StreamingParent;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises nested PKR capture through original occurrences and the existing public archive interface.</summary>
public sealed class NestedPkrCapturedInputTests
{
    private static readonly byte[] SmallPayload = [3, 17, 29, 41, 53, 67];

    /// <summary>Full bounded capture preserves duplicate occurrence order and legacy raw/zlib bytes independently of the parent.</summary>
    [Fact]
    public void ExactOccurrenceCapturesCompletePackageAndPreservesDuplicateMembers()
    {
        var raw = Fixture.Payload(160 * 1024 + 19);
        var package = Fixture.Package(("same.bin", raw, false), ("same.bin", SmallPayload, true));
        using var legacy = ArchiveFileSystem.TryOpen(package.ToArray(), "legacy.pkr", "missing/legacy.pkr");
        Assert.NotNull(legacy);
        using var input = new NestedPkrCapturedInputStream(package);
        var first = Fixture.Entry(package.Length);
        var selected = Fixture.Entry(package.Length);
        selected.Offset = 17;
        using var parent = new StreamingParent([first, selected], entry =>
        {
            Assert.Same(selected, entry);
            return input;
        });

        using var child = ((IArchiveFileSystem)parent).TryOpenNested(selected, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Same(parent, child.Parent);
        Assert.Equal(ArchiveAssetType.Pkr, child.Type);
        Assert.Equal(parent.NestingDepth + 1, child.NestingDepth);
        Assert.Equal(parent.ContainerPath, child.ContainerPath);
        Assert.Equal($"{parent.DisplayPath}::{selected.FullName}", child.DisplayPath);
        Assert.Equal(TestContext.Current.CancellationToken, parent.LastOpenToken);
        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(package.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
        Assert.Equal(legacy.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size, entry.CompressedSize, entry.IsCompressed)),
            child.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size, entry.CompressedSize, entry.IsCompressed)));
        Assert.Equal(2, child.Entries.Count);
        var duplicates = child.FindAllByName("same.bin");
        Assert.Equal(2, duplicates.Count);
        Assert.Same(child.Entries[0], duplicates[0]);
        Assert.Same(child.Entries[1], duplicates[1]);
        Assert.Same(child.Entries[0], child.FindByPath("assets/same.bin"));
        Assert.Equal(raw, legacy.ReadEntry(legacy.Entries[0]));
        Assert.Equal(SmallPayload, legacy.ReadEntry(legacy.Entries[1]));

        package.AsSpan().Clear();
        parent.Dispose();
        Assert.Equal(raw, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SmallPayload, child.ReadEntry(child.Entries[1]));
    }

    /// <summary>Actual file and weak-buffer parents dispatch the same nested bytes and leave the child independent of either carrier.</summary>
    /// <param name="physical">Whether the original parent reads a captured physical file instead of its weak buffer.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActualParentBackendsPreserveNestedBytesAfterRetirement(bool physical)
    {
        var package = Fixture.Package(("asset.bin", SmallPayload, true));
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "outer.pre");
        File.WriteAllBytes(path, package);
        var entry = Fixture.Entry(package.Length);
        using IArchiveFileSystem parent = physical
            ? new FileArchiveFileSystem(path, ArchiveAssetType.Pre, [entry], null)
            : new BufferArchiveFileSystem(package, "outer.pre", path, ArchiveAssetType.Pre, 0, [entry], null,
                () => package, null, null);

        using var child = parent.TryOpenNested(entry, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Same(parent, child.Parent);
        parent.Dispose();
        File.WriteAllBytes(path, SmallPayload);
        package.AsSpan().Clear();
        Assert.Equal(SmallPayload, child.ReadEntry(Assert.Single(child.Entries)));
    }

    /// <summary>Both actual parent backends preserve the original decoded-size limit even when a STORE range is tiny.</summary>
    /// <param name="physical">Whether the parent is backed by a physical carrier or its existing weak buffer.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActualParentBackendsKeepDeclaredIntegerSizeGate(bool physical)
    {
        var package = Fixture.Package(("asset.bin", SmallPayload, false));
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "outer.zip");
        File.WriteAllBytes(path, package);
        var entry = Fixture.Entry((long)int.MaxValue + 1);
        entry.CompressedSize = package.Length;
        using IArchiveFileSystem parent = physical
            ? new FileArchiveFileSystem(path, ArchiveAssetType.Zip, [entry], null)
            : new BufferArchiveFileSystem(package, "outer.zip", path, ArchiveAssetType.Zip, 0, [entry], null,
                () => package, null, null);

        Assert.Throws<InvalidDataException>(() => parent.ReadEntry(entry));
        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
    }

    /// <summary>Invalid magic, incomplete tables and empty catalogs retain the existing null result after full capture and source retirement.</summary>
    /// <param name="kind">The independently malformed or empty PKR layout.</param>
    [Theory]
    [InlineData("magic")]
    [InlineData("table")]
    [InlineData("empty")]
    public void RejectedCatalogRetiresCompleteOriginalInput(string kind)
    {
        var package = RejectedPackage(kind);
        using var input = new NestedPkrCapturedInputStream(package);
        var entry = Fixture.Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);

        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));

        Assert.Equal(package.Length, input.BytesRead);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>A canceled admission request never opens or materializes its selected parent occurrence.</summary>
    [Fact]
    public void PreCanceledAdmissionNeverOpensOriginalCursor()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var entry = Fixture.Entry(123);
        using var parent = new StreamingParent([entry], _ => throw new InvalidOperationException("Unexpected original open."));

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(entry, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, parent.OpenCalls);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Cancellation during bounded admission preserves the original token and retains any failed original close for explicit retry.</summary>
    /// <param name="failClose">Whether the original cursor also refuses its first retirement attempt.</param>
    /// <returns>Completion of the explicit retry when canceled admission retains pending input.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledCaptureRetiresOrRetainsOriginalCursor(bool failClose)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var package = Fixture.Package(("asset.bin", Fixture.Payload(80 * 1024), false));
        using var input = new NestedPkrCapturedInputStream(package)
        {
            AfterRead = cancellation.Cancel,
            CloseFailures = failClose ? 1 : 0
        };
        var entry = Fixture.Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(entry, cancellation.Token));
        try
        {
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.InRange(input.BytesRead, 1, package.Length - 1);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.Equal(failClose, input.CanRead);
            Assert.False(parent.WasDisposed);
            if (failClose)
            {
                Assert.Same(input.CloseFailure, failure.Data["PkrArchiveFileSystem.NestedInput.DiscoveryCleanupFailure"]);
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
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Cancellation during the final original close prevents publication of an otherwise valid captured package.</summary>
    [Fact]
    public void CancellationAtOriginalRetirementPreventsChildPublication()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var package = Fixture.Package(("asset.bin", SmallPayload, false));
        using var input = new NestedPkrCapturedInputStream(package) { AfterClose = cancellation.Cancel };
        var entry = Fixture.Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(entry, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(package.Length, input.BytesRead);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Admission tokens and later archive retirement cannot cancel or reposition independently captured raw or zlib member cursors.</summary>
    /// <param name="compressed">Whether the selected member requires the existing zlib snapshot decoder.</param>
    /// <returns>Independent reads using their own cancellation tokens after both archive owners retire.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapturedMemberCursorsOutliveAdmissionAndArchiveOwners(bool compressed)
    {
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var memberAdmission = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var package = Fixture.Package(("asset.bin", SmallPayload, compressed));
        using var input = new NestedPkrCapturedInputStream(package);
        var entry = Fixture.Entry(package.Length);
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
        var secondBytes = new byte[SmallPayload.Length];
        await second.ReadExactlyAsync(secondBytes, TestContext.Current.CancellationToken);
        Assert.Equal(SmallPayload, secondBytes);
        Assert.Equal(1, first.Position);

        child.Dispose();
        parent.Dispose();
        package.AsSpan().Clear();
        var remaining = new byte[SmallPayload.Length - 1];
        await first.ReadExactlyAsync(remaining, TestContext.Current.CancellationToken);
        Assert.Equal(SmallPayload[1..], remaining);
        second.Position = 0;
        Assert.Equal(SmallPayload[0], second.ReadByte());
        var readPosition = second.Position;
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            second.ReadExactlyAsync(new byte[1], memberAdmission.Token).AsTask());
        Assert.Equal(memberAdmission.Token, failure.CancellationToken);
        Assert.Equal(readPosition, second.Position);
        Assert.False(first.CanWrite);
        Assert.False(second.CanWrite);
    }

    /// <summary>Ordinary unreadable input remains a null result, while failed close retains the exact original failure and source owner.</summary>
    /// <param name="failClose">Whether the original cursor also refuses its first retirement attempt.</param>
    /// <returns>Completion of one explicit failed-owner retry when necessary.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SourceReadFailurePreservesLegacyResultAndRetryIdentity(bool failClose)
    {
        var package = Fixture.Package(("asset.bin", Fixture.Payload(12 * 1024), false));
        var original = new IOException("Original nested PKR tail is unreadable.");
        using var input = new NestedPkrCapturedInputStream(package)
        {
            ReadFailure = original,
            FailureOffset = 4093,
            CloseFailures = failClose ? 1 : 0
        };
        var entry = Fixture.Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);
        try
        {
            if (failClose)
            {
                Assert.Same(original, Assert.Throws<IOException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken)));
                Assert.Same(input.CloseFailure, original.Data["PkrArchiveFileSystem.NestedInput.DiscoveryCleanupFailure"]);
                Assert.True(input.CanRead);
            }
            else
            {
                Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
                Assert.False(input.CanRead);
            }
            Assert.Equal(4093, input.BytesRead);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.False(parent.WasDisposed);
        }
        finally
        {
            if (failClose)
            {
                await RetireFailureAsync(original);
            }
        }
        Assert.Equal(failClose ? 2 : 1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>A completed package is not published while its original cursor still refuses retirement, and explicit retry closes that exact cursor.</summary>
    /// <returns>Completion of the retained ordered owner without an automatic second close attempt.</returns>
    [Fact]
    public async Task CompletedCaptureRetainsFailedOriginalCloseUntilExplicitRetry()
    {
        var package = Fixture.Package(("asset.bin", SmallPayload, false));
        using var input = new NestedPkrCapturedInputStream(package) { CloseFailures = 1 };
        var entry = Fixture.Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);
        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        try
        {
            Assert.Same(input.CloseFailure, failure);
            Assert.Equal(package.Length, input.BytesRead);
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
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Builds only catalog rejections that the public nested PKR route historically normalizes to null.</summary>
    /// <param name="kind">Invalid magic, a truncated file table, or a valid empty catalog.</param>
    /// <returns>The complete malformed or empty original package.</returns>
    private static byte[] RejectedPackage(string kind)
    {
        if (kind == "empty")
        {
            return Fixture.Package();
        }
        var package = Fixture.Package(("asset.bin", SmallPayload, false));
        if (kind == "magic")
        {
            package[0] ^= 0xFF;
            return package;
        }
        if (kind == "table")
        {
            return package[..^1];
        }
        throw new ArgumentOutOfRangeException(nameof(kind));
    }

    /// <summary>Retries the existing ordered owner exposed by a failed original admission or close.</summary>
    /// <param name="failure">The original failure carrying the shared retirement marker.</param>
    /// <returns>Completion after one explicit retirement retry.</returns>
    private static async Task RetireFailureAsync(Exception failure)
    {
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await owner.DisposeAsync();
    }
}
