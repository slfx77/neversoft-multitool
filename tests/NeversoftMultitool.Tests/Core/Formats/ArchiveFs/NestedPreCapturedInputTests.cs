// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using Slfx77.Multitool.Media.Processes;
using Fixture = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedPreCapturedInputFixture;
using StreamingParent = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedJarCapturedInputTests.StreamingParent;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises nested PRE-family capture, existing parser/member semantics and original input retirement through the public archive interface.</summary>
public sealed class NestedPreCapturedInputTests
{
    private static readonly byte[] Payload = [3, 17, 29, 41, 53, 67];

    /// <summary>Plain and all supported compressed revisions retain the exact selected occurrence, full catalog and decoded bytes after parent retirement.</summary>
    /// <param name="revision">One is plain PRE; two through four are the original compressed grammars.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void OriginalOccurrenceCapturesCatalogAndMembers(int revision)
    {
        var raw = NestedPkrCapturedInputFixture.Payload(80 * 1024 + 19);
        var package = Fixture.Package(revision, ("same.bin", raw, false), ("same.bin", Payload, true));
        using var legacy = ArchiveFileSystem.TryOpen(package.ToArray(), "legacy.pre", "missing/legacy.pre");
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

        using var child = parent.TryOpenNested(selected, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Same(parent, child.Parent);
        Assert.Equal(revision == 1 ? ArchiveAssetType.Pre : ArchiveAssetType.CompressedPre, child.Type);
        Assert.Equal(parent.NestingDepth + 1, child.NestingDepth);
        Assert.Equal(parent.ContainerPath, child.ContainerPath);
        Assert.Equal($"{parent.DisplayPath}::{selected.FullName}", child.DisplayPath);
        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(TestContext.Current.CancellationToken, parent.LastOpenToken);
        Assert.Equal(package.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
        Assert.Equal(legacy.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size, entry.CompressedSize, entry.IsCompressed)),
            child.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size, entry.CompressedSize, entry.IsCompressed)));
        var duplicates = child.FindAllByName("same.bin");
        Assert.Equal(2, duplicates.Count);
        Assert.Same(child.Entries[0], duplicates[0]);
        Assert.Same(child.Entries[1], duplicates[1]);
        Assert.Equal(raw, legacy.ReadEntry(legacy.Entries[0]));
        Assert.Equal(Payload, legacy.ReadEntry(legacy.Entries[1]));

        parent.Dispose();
        package.AsSpan().Clear();
        Assert.Equal(raw, child.ReadEntry(child.Entries[0]));
        Assert.Equal(Payload, child.ReadEntry(child.Entries[1]));
    }

    /// <summary>Localized PRE names preserve plain/compressed identity, while a supported PRX remains compressed-only.</summary>
    /// <param name="extension">The existing alternate or localized extension.</param>
    /// <param name="revision">The independent plain or compressed fixture layout.</param>
    [Theory]
    [InlineData(".prd", 1)]
    [InlineData(".prd", 3)]
    [InlineData(".prf", 1)]
    [InlineData(".prf", 3)]
    [InlineData(".prg", 1)]
    [InlineData(".prg", 3)]
    [InlineData(".prx", 3)]
    public void ExistingAlternateExtensionsKeepTheirContentGates(string extension, int revision)
    {
        var package = Fixture.Package(revision, ("asset.bin", Payload, true));
        using var input = new NestedPkrCapturedInputStream(package);
        var entry = Fixture.Entry(package.Length, extension);
        using var parent = new StreamingParent([entry], _ => input);

        using var child = parent.TryOpenNested(entry, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Equal(revision == 1 ? ArchiveAssetType.Pre : ArchiveAssetType.CompressedPre, child.Type);
        Assert.Equal(Payload, child.ReadEntry(Assert.Single(child.Entries)));
        Assert.Equal(package.Length, input.BytesRead);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
    }

    /// <summary>Empty, truncated, unknown-version and non-PRE PRX inputs are rejected only after complete capture and original retirement.</summary>
    /// <param name="kind">The independent original rejection layout.</param>
    [Theory]
    [InlineData("plain-empty")]
    [InlineData("compressed-empty")]
    [InlineData("plain-truncated")]
    [InlineData("compressed-truncated")]
    [InlineData("unknown-version")]
    [InlineData("plain-prx")]
    [InlineData("elf-prx")]
    public void RejectedInputsPreserveCompleteOriginalAdmission(string kind)
    {
        var package = RejectedPackage(kind);
        var extension = kind.EndsWith("prx", StringComparison.Ordinal) ? ".prx" : ".pre";
        using var input = new NestedPkrCapturedInputStream(package);
        var entry = Fixture.Entry(package.Length, extension);
        using var parent = new StreamingParent([entry], _ => input);

        Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));

        Assert.Equal(package.Length, input.BytesRead);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Raw and LZSS member cursors retain independent positions and tokens after admission, child and parent retirement.</summary>
    /// <param name="revision">Plain PRE or a compressed PRE containing a literal-only LZSS member.</param>
    /// <returns>Independent asynchronous reads after both original archive owners retire.</returns>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task MemberCursorsSurviveArchiveRetirement(int revision)
    {
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var package = Fixture.Package(revision, ("asset.bin", Payload, true));
        using var input = new NestedPkrCapturedInputStream(package);
        var entry = Fixture.Entry(package.Length);
        using var parent = new StreamingParent([entry], _ => input);
        using var child = parent.TryOpenNested(entry, admission.Token);
        Assert.NotNull(child);
        var member = Assert.Single(child.Entries);
        using var first = child.OpenRead(member, admission.Token);
        using var second = child.OpenRead(member, TestContext.Current.CancellationToken);
        await admission.CancelAsync();
        Assert.Equal(Payload[0], first.ReadByte());
        Assert.Equal(0, second.Position);

        child.Dispose();
        parent.Dispose();
        package.AsSpan().Clear();
        var remaining = new byte[Payload.Length - 1];
        await first.ReadExactlyAsync(remaining, TestContext.Current.CancellationToken);
        Assert.Equal(Payload[1..], remaining);
        var whole = new byte[Payload.Length];
        await second.ReadExactlyAsync(whole, TestContext.Current.CancellationToken);
        Assert.Equal(Payload, whole);
        second.Position = 0;
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.ReadExactlyAsync(new byte[1], admission.Token).AsTask());
        Assert.Equal(admission.Token, failure.CancellationToken);
        Assert.Equal(0, second.Position);
        Assert.False(first.CanWrite);
        Assert.False(second.CanWrite);
    }

    /// <summary>Mid-capture cancellation preserves its token and retains a failed original close until an explicit owner retry.</summary>
    /// <param name="failClose">Whether the source refuses its first close.</param>
    /// <returns>Completion after any required explicit source-retirement retry.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledCaptureKeepsExactTokenAndCloseRetry(bool failClose)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var package = Fixture.Package(3, ("asset.bin", NestedPkrCapturedInputFixture.Payload(80 * 1024), false));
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
            if (failClose)
            {
                Assert.Same(input.CloseFailure, failure.Data["CapturedArchiveFileSystem.NestedPreInput.DiscoveryCleanupFailure"]);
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

    /// <summary>An original read error is normalized only when cleanup succeeds; failed cleanup preserves both exact original causes.</summary>
    /// <param name="failClose">Whether the cursor also refuses its first close.</param>
    /// <returns>Completion after one explicit failed-owner retry when needed.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadFailureAndCloseFailureRetainOriginalIdentity(bool failClose)
    {
        var package = Fixture.Package(1, ("asset.bin", NestedPkrCapturedInputFixture.Payload(12 * 1024), false));
        var original = new IOException("The original nested PRE tail is unreadable.");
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
                Assert.Same(input.CloseFailure, original.Data["CapturedArchiveFileSystem.NestedPreInput.DiscoveryCleanupFailure"]);
            }
            else
            {
                Assert.Null(parent.TryOpenNested(entry, TestContext.Current.CancellationToken));
            }
            Assert.Equal(4093, input.BytesRead);
            Assert.Equal(1, input.ReleaseAttempts);
            Assert.Equal(failClose, input.CanRead);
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

    /// <summary>Cancellation during successful original closure prevents publication of an otherwise valid captured PRE.</summary>
    [Fact]
    public void CancellationAtOriginalClosePreventsChildPublication()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var package = Fixture.Package(3, ("asset.bin", Payload, false));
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

    /// <summary>A parent member's already failed snapshot cannot be lost to the nested format-rejection policy.</summary>
    /// <param name="key">The existing encoded or decoded PRE snapshot marker exposed by failed parent preparation.</param>
    /// <returns>Completion after explicitly retrying the same failed private prerequisite.</returns>
    [Theory]
    [InlineData("PreEntrySnapshot.EncodedInputRetirement")]
    [InlineData("PreEntrySnapshot.DecodedInputRetirement")]
    public async Task ParentSnapshotFailureRemainsRetainable(string key)
    {
        using var pending = new NestedPkrCapturedInputStream([]) { CloseFailures = 1 };
        Assert.Same(pending.CloseFailure, Assert.Throws<IOException>(() => pending.Dispose()));
        var original = new IOException("The parent failed before returning its nested PRE cursor.");
        original.Data[key] = pending;
        var entry = Fixture.Entry(123);
        using var parent = new StreamingParent([entry], _ => throw original);

        Assert.Same(original, Assert.Throws<IOException>(() => parent.TryOpenNested(entry, TestContext.Current.CancellationToken)));
        Assert.Equal(1, pending.ReleaseAttempts);
        Assert.True(pending.CanRead);
        await RetireFailureAsync(original);
        Assert.Equal(2, pending.ReleaseAttempts);
        Assert.False(pending.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>An actual compressed PRE parent supplies its nested plain PRE through the existing bounded LZSS member path.</summary>
    /// <returns>Independent member reads after the compressed parent and original array retire.</returns>
    [Fact]
    public async Task CompressedParentKeepsNestedPlainChildIndependent()
    {
        var inner = Fixture.Package(1, ("asset.bin", Payload, false));
        var outer = Fixture.Package(3, ("child.pre", inner, true));
        using var parent = ArchiveFileSystem.TryOpen(outer, "outer.pre", "missing/outer.pre");
        Assert.NotNull(parent);
        using var child = parent.TryOpenNested(Assert.Single(parent.Entries), TestContext.Current.CancellationToken);
        Assert.NotNull(child);
        parent.Dispose();
        inner.AsSpan().Clear();
        outer.AsSpan().Clear();

        using var member = child.OpenRead(Assert.Single(child.Entries), TestContext.Current.CancellationToken);
        var actual = new byte[Payload.Length];
        await member.ReadExactlyAsync(actual, TestContext.Current.CancellationToken);

        Assert.Equal(ArchiveAssetType.Pre, child.Type);
        Assert.Equal(Payload, actual);
    }

    /// <summary>A fully captured archive is withheld while its original cursor refuses closure, and retry retires that same cursor.</summary>
    /// <returns>Completion after one explicit retained-owner retry.</returns>
    [Fact]
    public async Task CompletedCaptureKeepsFailedOriginalCloseUntilRetry()
    {
        var package = Fixture.Package(3, ("asset.bin", Payload, true));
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
        }
        finally
        {
            await RetireFailureAsync(failure);
        }
        Assert.Equal(2, input.ReleaseAttempts);
        Assert.False(input.CanRead);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>A canceled admission never opens the original PRE occurrence or allocates its snapshot.</summary>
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

    /// <summary>Builds only original rejection layouts, without invoking any production parser or decoder.</summary>
    /// <param name="kind">The selected malformed, empty or incompatible extension fixture.</param>
    /// <returns>The complete original bytes whose admission must be rejected.</returns>
    private static byte[] RejectedPackage(string kind)
    {
        if (kind == "plain-empty")
        {
            return Fixture.Package(1);
        }
        if (kind == "compressed-empty")
        {
            return Fixture.Package(3);
        }
        if (kind == "elf-prx")
        {
            return [0x7F, 0x45, 0x4C, 0x46, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        }
        var plain = kind is "plain-truncated" or "plain-prx";
        var package = Fixture.Package(plain ? 1 : 3, ("asset.bin", Payload, false));
        if (kind is "plain-truncated" or "compressed-truncated")
        {
            return package[..^1];
        }
        if (kind == "unknown-version")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(4), 0xABCD0005);
        }
        return package;
    }

    /// <summary>Retries only the existing ordered prerequisite published on an original failed admission.</summary>
    /// <param name="failure">The exact original exception carrying the recognized retained input marker.</param>
    /// <returns>Completion after an explicit cleanup retry.</returns>
    private static async Task RetireFailureAsync(Exception failure)
    {
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await owner.DisposeAsync();
    }
}
