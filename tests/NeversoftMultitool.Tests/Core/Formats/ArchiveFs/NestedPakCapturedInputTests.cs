// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Media.Processes;
using PakFixture = NeversoftMultitool.Tests.Core.Formats.Archives.PakRetainedArchiveFixture;
using StreamingParent = NeversoftMultitool.Tests.Core.Formats.ArchiveFs.NestedJarCapturedInputTests.StreamingParent;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises public nested PAK admission through exact original occurrences and independent captured members.</summary>
public sealed class NestedPakCapturedInputTests
{
    private static readonly byte[] SecondPayload = [7, 19, 31, 43, 55, 67];

    /// <summary>All raw layouts preserve legacy catalogs and bounded complete captures while later cursors outlive admission, parent and child.</summary>
    /// <param name="layout">LE resident, LE PAB, mixed GC MPK or raw Xenon PAB layout.</param>
    /// <returns>Completion after the admission token is canceled without changing independently admitted members.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task RawLayoutsPreserveCatalogBytesAndIndependentMembers(int layout)
    {
        var firstPayload = new byte[160 * 1024 + 19];
        new Random(67).NextBytes(firstPayload);
        var pair = PakFixture.Pair(layout, firstPayload, SecondPayload);
        using var primaryInput = new NestedPkrCapturedInputStream(pair.Primary);
        using var companionInput = new NestedPkrCapturedInputStream(pair.Companion ?? []);
        var primary = Entry(pair.Name, pair.Primary.Length);
        var companion = Companion(primary, pair.Companion?.Length ?? 0);
        using var parent = new StreamingParent(pair.Companion is null ? [primary] : [primary, companion], entry =>
        {
            if (ReferenceEquals(entry, primary))
            {
                return primaryInput;
            }
            Assert.Same(companion, entry);
            return companionInput;
        });
        Func<byte[]>? reloadCompanion = pair.Companion is null ? null : () => pair.Companion.ToArray();
        using var legacy = ArchiveFileSystem.TryOpenNested(pair.Primary.ToArray(), pair.Name, "legacy", "missing/legacy",
            1, null, () => pair.Primary.ToArray(), pair.Companion?.ToArray(), reloadCompanion);
        Assert.NotNull(legacy);
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        using var child = parent.TryOpenNested(primary, admission.Token);

        Assert.NotNull(child);
        Assert.Same(parent, child.Parent);
        Assert.Equal(ArchiveAssetType.Pak, child.Type);
        Assert.Equal($"{parent.DisplayPath}::{primary.FullName}", child.DisplayPath);
        Assert.Equal(parent.ContainerPath, child.ContainerPath);
        Assert.Equal(parent.NestingDepth + 1, child.NestingDepth);
        Assert.Equal(pair.Companion is null ? 1 : 2, parent.OpenCalls);
        Assert.Equal(admission.Token, parent.LastOpenToken);
        AssertCaptured(primaryInput, pair.Primary.Length);
        if (pair.Companion is not null)
        {
            AssertCaptured(companionInput, pair.Companion.Length);
        }
        Assert.Equal(legacy.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size, entry.IsCompressed, entry.InCompanion)),
            child.Entries.Select(entry => (entry.FullName, entry.Offset, entry.Size, entry.IsCompressed, entry.InCompanion)));
        Assert.Equal(2, child.Entries.Count);
        Assert.Equal(firstPayload, legacy.ReadEntry(legacy.Entries[0]));
        Assert.Equal(SecondPayload, legacy.ReadEntry(legacy.Entries[1]));
        Assert.Equal(firstPayload, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[1]));
        await admission.CancelAsync();
        using var first = child.OpenRead(child.Entries[0], TestContext.Current.CancellationToken);
        using var independent = child.OpenRead(child.Entries[0], TestContext.Current.CancellationToken);
        using var second = child.OpenRead(child.Entries[1], TestContext.Current.CancellationToken);
        Assert.Equal(firstPayload[0], first.ReadByte());
        Assert.Equal(0, independent.Position);
        pair.Primary.AsSpan().Clear();
        if (pair.Companion is not null)
        {
            pair.Companion.AsSpan().Clear();
        }
        parent.Dispose();
        child.Dispose();

        var firstTail = new byte[firstPayload.Length - 1];
        await first.ReadExactlyAsync(firstTail, TestContext.Current.CancellationToken);
        Assert.Equal(firstPayload.AsSpan(1).ToArray(), firstTail);
        var complete = new byte[firstPayload.Length];
        await independent.ReadExactlyAsync(complete, TestContext.Current.CancellationToken);
        Assert.Equal(firstPayload, complete);
        var last = new byte[SecondPayload.Length];
        await second.ReadExactlyAsync(last, TestContext.Current.CancellationToken);
        Assert.Equal(SecondPayload, last);
        Assert.Equal(-1, second.ReadByte());
    }

    /// <summary>The exact selected primary and first same-directory companion win despite repeated basenames and paths.</summary>
    [Fact]
    public void ExactOccurrencesPreserveFirstSameDirectoryCompanion()
    {
        var pair = PakFixture.Pair(1, SecondPayload, SecondPayload);
        var earlier = Entry(pair.Name, pair.Primary.Length);
        var selected = Entry(pair.Name, pair.Primary.Length);
        selected.Offset = 17;
        var elsewhere = Companion(selected, pair.Companion!.Length);
        elsewhere.Directory = "elsewhere";
        var first = Companion(selected, pair.Companion.Length);
        var duplicate = Companion(selected, pair.Companion.Length);
        using var input = new NestedPkrCapturedInputStream(pair.Primary);
        using var data = new NestedPkrCapturedInputStream(pair.Companion);
        using var parent = new StreamingParent([elsewhere, earlier, selected, first, duplicate], entry =>
        {
            if (ReferenceEquals(entry, selected))
            {
                return input;
            }
            Assert.Same(first, entry);
            return data;
        });

        using var child = parent.TryOpenNested(selected, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Equal(2, parent.OpenCalls);
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[1]));
        AssertCaptured(input, pair.Primary.Length);
        AssertCaptured(data, pair.Companion.Length);
    }

    /// <summary>A companion descriptor at or below the legacy 32-byte threshold is not opened even when its hidden payload could be larger.</summary>
    /// <param name="declaredSize">The original optional-companion metadata extent.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public void SmallCompanionDescriptorIsNotOpened(long declaredSize)
    {
        var pair = PakFixture.Pair(0, SecondPayload, SecondPayload);
        var primary = Entry(pair.Name, pair.Primary.Length);
        var companion = Companion(primary, declaredSize);
        using var input = new NestedPkrCapturedInputStream(pair.Primary);
        using var parent = new StreamingParent([primary, companion], entry =>
        {
            Assert.Same(primary, entry);
            return input;
        });

        using var child = parent.TryOpenNested(primary, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Equal(1, parent.OpenCalls);
        Assert.All(child.Entries, entry => Assert.False(entry.IsCompressed));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[1]));
    }

    /// <summary>Ordinary unreadable optional companion input remains absent while a valid resident primary is usable.</summary>
    [Fact]
    public void OrdinaryCompanionOpenFailureRemainsAbsent()
    {
        var pair = PakFixture.Pair(0, SecondPayload, SecondPayload);
        var primary = Entry(pair.Name, pair.Primary.Length);
        var companion = Companion(primary, 96);
        using var input = new NestedPkrCapturedInputStream(pair.Primary);
        using var parent = new StreamingParent([primary, companion], entry =>
        {
            if (ReferenceEquals(entry, primary))
            {
                return input;
            }
            Assert.Same(companion, entry);
            throw new IOException("Original optional companion is unreadable.");
        });

        using var child = parent.TryOpenNested(primary, TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.Equal(2, parent.OpenCalls);
        Assert.All(child.Entries, entry => Assert.False(entry.IsCompressed));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[1]));
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Existing empty and malformed rejection still returns null through a parent supporting the unchanged nonraw fallback.</summary>
    /// <param name="empty">Whether the original source is a valid zero-entry table rather than malformed data.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyAndMalformedCatalogsRemainNull(bool empty)
    {
        var primary = empty ? PakFixture.Little() : new byte[64];
        using var parent = BufferedParent(primary, null, "child.pak.ps2");

        Assert.Null(parent.TryOpenNested(parent.Entries[0], TestContext.Current.CancellationToken));
    }

    /// <summary>Wrapped Deflate and LZSS Xenon buffers use deliberately repaired decoded coordinates for both original payloads.</summary>
    /// <param name="layout">The existing compressed primary/companion wrapper.</param>
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void CompressedWrappersReadDecodedRanges(int layout)
    {
        var pair = PakFixture.Pair(layout, SecondPayload, SecondPayload);
        using var parent = BufferedParent(pair.Primary, pair.Companion, pair.Name);

        using var child = parent.TryOpenNested(parent.Entries[0], TestContext.Current.CancellationToken);

        Assert.NotNull(child);
        Assert.IsType<BufferArchiveFileSystem>(child);
        Assert.Equal(2, child.Entries.Count);
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[1]));
    }

    /// <summary>Pre-canceled admission does not open either original occurrence.</summary>
    /// <returns>Completion after the caller cancellation signal is drained.</returns>
    [Fact]
    public async Task PreCanceledAdmissionDoesNotOpenInputs()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var primary = Entry("child.pak.ps2", 128);
        using var parent = new StreamingParent([primary], _ => throw new InvalidOperationException("Unexpected open."));

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(primary, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, parent.OpenCalls);
        Assert.False(parent.WasDisposed);
    }

    /// <summary>Cancellation while copying the selected companion retains its original token and failed cursor until explicit retry.</summary>
    /// <param name="failClose">Whether the canceled original companion also rejects its first close.</param>
    /// <returns>Completion after the signal and any retained companion cleanup finish.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanionCancellationRetiresOrRetainsExactInput(bool failClose)
    {
        var pair = PakFixture.Pair(1, SecondPayload, SecondPayload);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task? canceled = null;
        using var primaryInput = new NestedPkrCapturedInputStream(pair.Primary);
        using var companionInput = new NestedPkrCapturedInputStream(pair.Companion!)
        {
            AfterRead = () => canceled ??= cancellation.CancelAsync(), CloseFailures = failClose ? 1 : 0
        };
        var primary = Entry(pair.Name, pair.Primary.Length);
        var companion = Companion(primary, pair.Companion!.Length);
        using var parent = new StreamingParent([primary, companion], entry =>
            ReferenceEquals(entry, primary) ? primaryInput : companionInput);

        var failure = Assert.Throws<OperationCanceledException>(() => parent.TryOpenNested(primary, cancellation.Token));
        try
        {
            Assert.NotNull(canceled);
            await canceled;
            Assert.Equal(cancellation.Token, failure.CancellationToken);
            Assert.Equal(1, companionInput.ReleaseAttempts);
            Assert.Equal(failClose, companionInput.CanRead);
            Assert.False(primaryInput.CanRead);
            Assert.False(parent.WasDisposed);
            if (failClose)
            {
                Assert.Same(companionInput.CloseFailure,
                    failure.Data["CapturedArchiveFileSystem.NestedPakCompanion.DiscoveryCleanupFailure"]);
            }
        }
        finally
        {
            if (failClose)
            {
                await RetireFailureAsync(failure);
            }
        }
        Assert.False(companionInput.CanRead);
        Assert.Equal(failClose ? 2 : 1, companionInput.ReleaseAttempts);
    }

    /// <summary>A companion read error with a separate failed close remains the exact primary error and never becomes optional absence.</summary>
    /// <returns>Completion after the same failed companion owner is explicitly retried.</returns>
    [Fact]
    public async Task CompanionReadAndCloseFailurePreserveOriginalAndRetry()
    {
        var pair = PakFixture.Pair(1, new byte[80 * 1024], SecondPayload);
        var original = new IOException("Original selected companion read failed.");
        using var primaryInput = new NestedPkrCapturedInputStream(pair.Primary);
        using var companionInput = new NestedPkrCapturedInputStream(pair.Companion!)
        {
            ReadFailure = original, FailureOffset = 37, CloseFailures = 1
        };
        var primary = Entry(pair.Name, pair.Primary.Length);
        var companion = Companion(primary, pair.Companion!.Length);
        using var parent = new StreamingParent([primary, companion], entry =>
            ReferenceEquals(entry, primary) ? primaryInput : companionInput);

        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(primary, TestContext.Current.CancellationToken));
        try
        {
            Assert.Same(original, failure);
            Assert.Same(companionInput.CloseFailure,
                failure.Data["CapturedArchiveFileSystem.NestedPakCompanion.DiscoveryCleanupFailure"]);
            Assert.Equal(1, companionInput.ReleaseAttempts);
            Assert.True(companionInput.CanRead);
            Assert.False(primaryInput.CanRead);
            Assert.False(parent.WasDisposed);
        }
        finally
        {
            await RetireFailureAsync(failure);
        }
        Assert.Equal(2, companionInput.ReleaseAttempts);
        Assert.False(companionInput.CanRead);
    }

    /// <summary>A completely copied companion cannot publish a child when its exact original cursor fails closure.</summary>
    /// <returns>Completion after the retained original cursor and snapshot are explicitly retired.</returns>
    [Fact]
    public async Task CompletedCompanionCloseFailureBlocksPublicationWithoutRetry()
    {
        var pair = PakFixture.Pair(1, SecondPayload, SecondPayload);
        using var primaryInput = new NestedPkrCapturedInputStream(pair.Primary);
        using var companionInput = new NestedPkrCapturedInputStream(pair.Companion!) { CloseFailures = 1 };
        var primary = Entry(pair.Name, pair.Primary.Length);
        var companion = Companion(primary, pair.Companion!.Length);
        using var parent = new StreamingParent([primary, companion], entry =>
            ReferenceEquals(entry, primary) ? primaryInput : companionInput);

        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(primary, TestContext.Current.CancellationToken));
        try
        {
            Assert.Same(companionInput.CloseFailure, failure);
            Assert.Equal(pair.Companion.Length, companionInput.BytesRead);
            Assert.Equal(1, companionInput.ReleaseAttempts);
            Assert.True(companionInput.CanRead);
            Assert.False(primaryInput.CanRead);
            Assert.False(parent.WasDisposed);
        }
        finally
        {
            await RetireFailureAsync(failure);
        }
        Assert.Equal(2, companionInput.ReleaseAttempts);
        Assert.False(companionInput.CanRead);
    }

    /// <summary>Creates a selected original descriptor without resolving it through the parent's name index.</summary>
    /// <param name="name">The existing PAK or APK filename including its platform suffix.</param>
    /// <param name="size">The parent's declared selected occurrence extent.</param>
    /// <returns>The original directory-qualified descriptor.</returns>
    private static ArchiveEntry Entry(string name, long size) => new() { Name = name, Directory = "packages", Size = size };

    /// <summary>Creates the existing PAB or MPK sibling identity in the same parent directory.</summary>
    /// <param name="primary">The exact primary descriptor.</param>
    /// <param name="size">The original optional descriptor extent.</param>
    /// <returns>The same-directory companion without basename-only lookup.</returns>
    private static ArchiveEntry Companion(ArchiveEntry primary, long size) => new()
    {
        Name = Path.GetFileName(NeversoftMultitool.Core.Formats.Archives.PakArchive.GetPabPath(primary.Name)),
        Directory = primary.Directory, Size = size
    };

    /// <summary>Uses the actual old buffer parent for malformed and compressed-wrapper compatibility paths.</summary>
    /// <param name="primary">The original nested primary bytes.</param>
    /// <param name="companion">The original sibling bytes, if present.</param>
    /// <param name="name">The original source filename.</param>
    /// <returns>A parent whose requested arrays and entry streams share the same fixed carrier.</returns>
    private static BufferArchiveFileSystem BufferedParent(byte[] primary, byte[]? companion, string name)
    {
        var carrier = new byte[primary.Length + (companion?.Length ?? 0)];
        primary.CopyTo(carrier, 0);
        var selected = Entry(name, primary.Length);
        ArchiveEntry[] entries = [selected];
        if (companion is not null)
        {
            companion.CopyTo(carrier, primary.Length);
            var sibling = Companion(selected, companion.Length);
            sibling.Offset = primary.Length;
            entries = [selected, sibling];
        }
        return new BufferArchiveFileSystem(carrier, "outer.pre", "missing/outer.pre", ArchiveAssetType.Pre,
            0, entries, null, () => carrier, null, null);
    }

    /// <summary>Checks full original-source capture and source-close-before-publication without assuming raw detection reads only once.</summary>
    /// <param name="input">The exact original cursor observed by the fixture.</param>
    /// <param name="length">The complete source extent that must have been captured.</param>
    private static void AssertCaptured(NestedPkrCapturedInputStream input, int length)
    {
        Assert.True(input.BytesRead >= length);
        Assert.InRange(input.MaximumRequest, 1, 64 * 1024);
        Assert.Equal(1, input.ReleaseAttempts);
        Assert.False(input.CanRead);
    }

    /// <summary>Retries only the exact failed ordered capture owner attached to the original failure.</summary>
    /// <param name="failure">The original exception retaining the unfinished cursor and snapshot.</param>
    /// <returns>Completion of the existing owner's explicit retry.</returns>
    private static async Task RetireFailureAsync(Exception failure)
    {
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await owner.DisposeAsync();
    }
}
