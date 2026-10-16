// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Media.Processes;
using Fixture = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedMobileCapturedInputFixture;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Checks actual nested mobile routing, complete bounded capture, decoding and independent source retirement.</summary>
public sealed class NestedMobileCapturedInputTests
{
    private static readonly byte[] Second = [7, 13, 29, 53];

    /// <summary>Uses the selected occurrence and retains independent member bytes after every archive owner retires.</summary>
    /// <param name="type">The existing nested mobile grammar.</param>
    [Theory]
    [InlineData(ArchiveAssetType.J2meResource)]
    [InlineData(ArchiveAssetType.Zodiac)]
    [InlineData(ArchiveAssetType.Dtrz)]
    public void BoundedCapturePreservesExactOccurrenceAndIndependentMembers(ArchiveAssetType type)
    {
        var expected = Fixture.Payload();
        var bytes = Fixture.Package(type, expected, Second);
        var selected = Fixture.Entry(type, bytes.Length);
        var duplicate = Fixture.Entry(type, bytes.Length);
        selected.Offset = 17;
        using var original = new NestedPkrCapturedInputStream(bytes);
        using var parent = new NestedMobileParentFileSystem([duplicate, selected], entry =>
        {
            Assert.Same(selected, entry);
            return original;
        });
        using var legacy = ArchiveFileSystem.TryOpen(bytes, selected.Name, "legacy");
        using var child = parent.TryOpenNested(selected, TestContext.Current.CancellationToken);

        Assert.NotNull(legacy);
        Assert.NotNull(child);
        Assert.Equal(type, child.Type);
        Assert.Same(parent, child.Parent);
        Assert.Equal(parent.NestingDepth + 1, child.NestingDepth);
        Assert.Equal(parent.ContainerPath, child.ContainerPath);
        Assert.Equal($"{parent.DisplayPath}::{selected.FullName}", child.DisplayPath);
        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(TestContext.Current.CancellationToken, parent.LastOpenToken);
        Assert.Equal(bytes.Length, original.BytesRead);
        Assert.InRange(original.MaximumRequest, 1, 64 * 1024);
        Assert.Equal(1, original.ReleaseAttempts);
        Assert.False(original.CanRead);
        Assert.False(parent.WasDisposed);
        Assert.Equal(2, child.Entries.Count);
        Assert.Equal(legacy.Entries.Select(Describe), child.Entries.Select(Describe));
        Assert.Equal(expected, child.ReadEntry(child.Entries[0]));
        Assert.Equal(Second, child.ReadEntry(child.Entries[1]));

        using var first = child.OpenRead(child.Entries[0], TestContext.Current.CancellationToken);
        using var second = child.OpenRead(child.Entries[1], TestContext.Current.CancellationToken);
        Assert.False(first.CanWrite);
        Assert.IsNotType<MemoryStream>(first);
        child.Dispose();
        parent.Dispose();
        bytes.AsSpan().Clear();
        var actual = new byte[expected.Length];
        first.ReadExactly(actual);
        Assert.Equal(expected, actual);
        Assert.Equal(-1, first.ReadByte());
        first.Position = 19;
        Assert.Equal(expected[19], first.ReadByte());
        var actualSecond = new byte[Second.Length];
        second.ReadExactly(actualSecond);
        Assert.Equal(Second, actualSecond);
        Assert.True(parent.WasDisposed);
        Assert.Throws<ObjectDisposedException>(() => child.OpenRead(child.Entries[0], TestContext.Current.CancellationToken));
    }

    /// <summary>Cancels an actual fragmented original capture without publishing a partial child or losing the token.</summary>
    /// <param name="type">The existing nested mobile grammar.</param>
    [Theory]
    [InlineData(ArchiveAssetType.J2meResource)]
    [InlineData(ArchiveAssetType.Zodiac)]
    [InlineData(ArchiveAssetType.Dtrz)]
    public void CancellationDuringCaptureRetainsTokenAndClosesOriginal(ArchiveAssetType type)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var bytes = Fixture.Package(type, Fixture.Payload(), Second);
        using var original = new NestedPkrCapturedInputStream(bytes) { AfterRead = canceled.Cancel };
        var entry = Fixture.Entry(type, bytes.Length);
        using var parent = new NestedMobileParentFileSystem([entry], _ => original);

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => parent.TryOpenNested(entry, canceled.Token));

        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(1, original.ReleaseAttempts);
        Assert.False(original.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Retains an original close failure as a source prerequisite and permits an explicit cleanup retry.</summary>
    /// <param name="type">The existing nested mobile grammar.</param>
    /// <returns>Completion after the original cursor is closed on the second attempt.</returns>
    [Theory]
    [InlineData(ArchiveAssetType.J2meResource)]
    [InlineData(ArchiveAssetType.Zodiac)]
    [InlineData(ArchiveAssetType.Dtrz)]
    public async Task MarkedCloseFailureEscapesAndRetiresOnRetry(ArchiveAssetType type)
    {
        var bytes = Fixture.Package(type, Second, Second);
        using var original = new NestedPkrCapturedInputStream(bytes) { CloseFailures = 1 };
        var entry = Fixture.Entry(type, bytes.Length);
        using var parent = new NestedMobileParentFileSystem([entry], _ => original);
        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        try
        {
            Assert.Same(original.CloseFailure, failure);
            Assert.Equal(bytes.Length, original.BytesRead);
            Assert.Equal(1, original.ReleaseAttempts);
            Assert.True(original.CanRead);
            Assert.False(parent.WasDisposed);
        }
        finally
        {
            var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            await owner.DisposeAsync();
        }
        Assert.Equal(2, original.ReleaseAttempts);
        Assert.False(original.CanRead);
        Assert.Equal(1, parent.OpenCalls);
    }

    /// <summary>Rejects malformed metadata only after the original complete encoded extent has been captured and retired.</summary>
    /// <param name="type">The existing nested mobile grammar.</param>
    [Theory]
    [InlineData(ArchiveAssetType.J2meResource)]
    [InlineData(ArchiveAssetType.Zodiac)]
    [InlineData(ArchiveAssetType.Dtrz)]
    public void MalformedCompleteInputRetiresOriginalBeforeReturningNull(ArchiveAssetType type)
    {
        var bytes = Fixture.Package(type, Second, Second);
        bytes.AsSpan(0, 4).Clear();
        using var original = new NestedPkrCapturedInputStream(bytes);
        var entry = Fixture.Entry(type, bytes.Length);
        using var parent = new NestedMobileParentFileSystem([entry], _ => original);

        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        Assert.Equal(bytes.Length, original.BytesRead);
        Assert.Equal(1, original.ReleaseAttempts);
        Assert.False(original.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Normalizes an ordinary parent read failure only after the opened cursor is retired.</summary>
    /// <param name="type">The existing nested mobile grammar.</param>
    [Theory]
    [InlineData(ArchiveAssetType.J2meResource)]
    [InlineData(ArchiveAssetType.Zodiac)]
    [InlineData(ArchiveAssetType.Dtrz)]
    public void ReadFailureRetiresOriginalAndReturnsNull(ArchiveAssetType type)
    {
        var bytes = Fixture.Package(type, Fixture.Payload(), Second);
        using var original = new NestedPkrCapturedInputStream(bytes)
        {
            ReadFailure = new IOException("Original member read failed."),
            FailureOffset = 4093
        };
        var entry = Fixture.Entry(type, bytes.Length);
        using var parent = new NestedMobileParentFileSystem([entry], _ => original);

        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        Assert.Equal(4093, original.BytesRead);
        Assert.Equal(1, original.ReleaseAttempts);
        Assert.False(original.CanRead);
    }

    /// <summary>Preserves nesting and precanceled-token gates without opening the parent member.</summary>
    /// <param name="type">The existing nested mobile grammar.</param>
    [Theory]
    [InlineData(ArchiveAssetType.J2meResource)]
    [InlineData(ArchiveAssetType.Zodiac)]
    [InlineData(ArchiveAssetType.Dtrz)]
    public void NestingAndCancellationGatesDoNotOpenInput(ArchiveAssetType type)
    {
        var entry = Fixture.Entry(type, 100);
        using var parent = new NestedMobileParentFileSystem([entry],
            _ => throw new InvalidOperationException("No original input may be opened."),
            ArchiveFileSystem.MaxNestingDepth);
        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        var token = new CancellationToken(canceled: true);
        var failure = Assert.ThrowsAny<OperationCanceledException>(() => parent.TryOpenNested(entry, token));
        Assert.Equal(token, failure.CancellationToken);
        Assert.Equal(0, parent.OpenCalls);
    }

    /// <summary>Preserves content-plus-name resource admission, including the original complete-input boundary.</summary>
    /// <param name="name">A RAW filename that the existing resource-name policy rejects.</param>
    [Theory]
    [InlineData("table.raw")]
    [InlineData("res1.raw")]
    [InlineData("res02.raw")]
    [InlineData("res256.raw")]
    [InlineData("other.raw")]
    public void InvalidResourceNameStillRejectsValidResourceBytes(string name)
    {
        var bytes = Fixture.Package(ArchiveAssetType.J2meResource, Second, Second);
        var entry = Fixture.Entry(ArchiveAssetType.J2meResource, bytes.Length);
        entry.Name = name;
        using var original = new NestedPkrCapturedInputStream(bytes);
        using var parent = new NestedMobileParentFileSystem([entry], _ => original);

        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
        Assert.Equal(bytes.Length, original.BytesRead);
        Assert.Equal(1, original.ReleaseAttempts);
        Assert.False(original.CanRead);
    }

    /// <summary>Retains exact decoded-length checks and keeps later members usable after a malformed DEFLATE body.</summary>
    /// <param name="delta">The declared decoded size's difference from the actual first member.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void DtrzDecodedLengthMismatchRetainsFailureAndOtherMembers(int delta)
    {
        var bytes = Fixture.Package(ArchiveAssetType.Dtrz, [2, 3, 5, 7, 11], Second, delta);
        var entry = Fixture.Entry(ArchiveAssetType.Dtrz, bytes.Length);
        using var original = new NestedPkrCapturedInputStream(bytes);
        using var parent = new NestedMobileParentFileSystem([entry], _ => original);
        using var legacy = ArchiveFileSystem.TryOpen(bytes, entry.Name, "legacy");
        using var child = parent.TryOpenNested(entry, TestContext.Current.CancellationToken);
        Assert.NotNull(legacy);
        Assert.NotNull(child);
        var expected = Assert.Throws<InvalidDataException>(() => legacy.ReadEntry(legacy.Entries[0]));

        var failure = Assert.Throws<InvalidDataException>(() => child.OpenRead(child.Entries[0],
            TestContext.Current.CancellationToken));

        Assert.Equal(expected.Message, failure.Message);
        Assert.Equal(Second, child.ReadEntry(child.Entries[1]));
        using var cursor = child.OpenRead(child.Entries[1], TestContext.Current.CancellationToken);
        var actual = new byte[Second.Length];
        cursor.ReadExactly(actual);
        Assert.Equal(Second, actual);
        Assert.False(original.CanRead);
    }

    /// <summary>Selects the original ordered names, source coordinates, extents and overloaded flags.</summary>
    /// <param name="entry">The original descriptor from either retained backend.</param>
    /// <returns>Its source identity and unchanged storage interpretation.</returns>
    private static (string, long, long, long, bool, bool, uint) Describe(ArchiveEntry entry)
        => (entry.FullName, entry.Offset, entry.Size, entry.CompressedSize, entry.IsCompressed, entry.InCompanion, entry.Crc);
}
