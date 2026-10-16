// SPDX-License-Identifier: 0BSD

using System.Reflection;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Media.Processes;
using PakFixture = NeversoftMultitool.Tests.Core.Formats.Archives.PakRetainedArchiveFixture;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises captured LZSS coordinates and malformed Deflate admission without changing codec interpretation.</summary>
public sealed class NestedPakWrappedCoordinateTests
{
    private static readonly byte[] FirstPayload = [11, 23, 37, 41, 53];
    private static readonly byte[] SecondPayload = [67, 71, 83, 97, 101, 113];

    /// <summary>LZSS primary/PAB snapshots remain independent of parent reloads and retirement while both read APIs retain exact bytes.</summary>
    /// <param name="layout">The existing all-literal LZSS wrapper decoded into private captured coordinates.</param>
    /// <returns>Completion after a prepared member also survives both filesystem retirements.</returns>
    [Theory]
    [InlineData(5)]
    public async Task CapturedCoordinatesKeepOriginalParentOccurrencesAndIndependentMembers(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        var pair = PakFixture.Pair(layout, FirstPayload, SecondPayload);
        var reloads = 0;
        using var parent = CreateParent(pair.Primary, pair.Companion!, pair.Name, () => reloads++);
        using var opened = parent.TryOpenNested(parent.Entries[0], token);
        var child = Assert.IsType<CapturedArchiveFileSystem>(opened);
        var original = GetWeakBuffer(parent, "_buffer");
        Assert.Equal(0, reloads);
        original.SetTarget(null!);
        pair.Primary.AsSpan().Clear();
        pair.Companion!.AsSpan().Clear();
        parent.Dispose();
        await AssertBothReadApisAsync(child, child.Entries[0], FirstPayload, token);
        await AssertBothReadApisAsync(child, child.Entries[1], SecondPayload, token);
        Assert.Equal(0, reloads);
        await AssertBothReadApisAsync(child, child.Entries[1], SecondPayload, token);
        await AssertBothReadApisAsync(child, child.Entries[0], FirstPayload, token);
        Assert.Equal(0, reloads);
        await using var member = child.OpenRead(child.Entries[1], token);
        child.Dispose();
        parent.Dispose();
        var bytes = new byte[SecondPayload.Length];
        await member.ReadExactlyAsync(bytes, token);
        Assert.Equal(SecondPayload, bytes);
        Assert.Equal(0, await member.ReadAsync(new byte[1], token));
    }

    /// <summary>Mutating the original wrapper cannot replace an already captured decoded primary or companion.</summary>
    [Fact]
    public void CapturedPrimaryDoesNotReinterpretMutatedOriginalWrapper()
    {
        var pair = PakFixture.Pair(5, FirstPayload, SecondPayload);
        var reloads = 0;
        using var parent = CreateParent(pair.Primary, pair.Companion!, pair.Name, () => reloads++);
        using var opened = parent.TryOpenNested(parent.Entries[0], TestContext.Current.CancellationToken);
        var child = Assert.IsType<CapturedArchiveFileSystem>(opened);
        GetWeakBuffer(parent, "_buffer").SetTarget(null!);
        pair.Primary.AsSpan().Clear();

        Assert.Equal(FirstPayload, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[1]));
        Assert.Equal(0, reloads);
    }

    /// <summary>Missing and historical stub companions stay absent even when a later duplicate has ordinary data.</summary>
    /// <param name="stubSize">Minus one for no companion occurrence, or the first occurrence's historical stub extent.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(32)]
    public void CompanionStubGateDoesNotOpenALaterDuplicate(int stubSize)
    {
        var raw = PakFixture.Stored(true, true,
            ("assets/first.bin", PakFixture.QbType, 0u, FirstPayload),
            ("assets/second.bin", PakFixture.QbType, 0u, SecondPayload));
        var encoded = WrapLzss(raw);
        var selected = new ArchiveEntry { Name = "resident.pak.xen", Directory = "packages", Size = encoded.Length };
        var entries = new List<ArchiveEntry> { selected };
        if (stubSize >= 0)
        {
            var name = Path.GetFileName(PakArchive.GetPabPath(selected.Name));
            entries.Add(new ArchiveEntry { Name = name, Directory = selected.Directory, Size = stubSize });
            entries.Add(new ArchiveEntry { Name = name, Directory = selected.Directory, Size = 96 });
        }
        using var primary = new NestedPkrCapturedInputStream(encoded);
        using var parent = new NestedMobileParentFileSystem(entries, entry =>
        {
            Assert.Same(selected, entry);
            return primary;
        });

        using var child = Assert.IsType<CapturedArchiveFileSystem>(parent.TryOpenNested(selected,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, parent.OpenCalls);
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.All(child.Entries, entry => Assert.False(entry.IsCompressed));
        parent.Dispose();
        Assert.Equal(FirstPayload, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[1]));
    }

    /// <summary>Same-directory lookup keeps the first exact companion occurrence and never reopens either encoded original.</summary>
    [Fact]
    public void FirstExactCompanionOccurrenceIsCapturedOnce()
    {
        var pair = PakFixture.Pair(5, FirstPayload, SecondPayload);
        var companionBytes = Assert.IsType<byte[]>(pair.Companion);
        var selected = new ArchiveEntry { Name = pair.Name, Directory = "packages", Size = pair.Primary.Length };
        var companion = new ArchiveEntry
        {
            Name = Path.GetFileName(PakArchive.GetPabPath(pair.Name)), Directory = selected.Directory,
            Size = companionBytes.Length
        };
        var otherDirectory = new ArchiveEntry { Name = companion.Name, Directory = "other", Size = companion.Size };
        var duplicate = new ArchiveEntry { Name = companion.Name, Directory = selected.Directory, Size = companion.Size };
        using var primary = new NestedPkrCapturedInputStream(pair.Primary);
        using var secondary = new NestedPkrCapturedInputStream(companionBytes);
        using var parent = new NestedMobileParentFileSystem([otherDirectory, selected, companion, duplicate], entry =>
        {
            if (ReferenceEquals(entry, selected))
            {
                return primary;
            }
            if (ReferenceEquals(entry, companion))
            {
                return secondary;
            }
            throw new InvalidOperationException("A different companion occurrence was opened.");
        });

        using var child = Assert.IsType<CapturedArchiveFileSystem>(parent.TryOpenNested(selected,
            TestContext.Current.CancellationToken));

        Assert.Equal(2, parent.OpenCalls);
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(1, secondary.ReleaseAttempts);
        pair.Primary.AsSpan().Clear();
        companionBytes.AsSpan().Clear();
        parent.Dispose();
        Assert.Equal(FirstPayload, child.ReadEntry(child.Entries[0]));
        Assert.Equal(SecondPayload, child.ReadEntry(child.Entries[1]));
        Assert.Equal(2, parent.OpenCalls);
    }

    /// <summary>Cancellation during bounded LZSS capture retains its original token and retires the selected cursor before companion work.</summary>
    [Fact]
    public void CancellationRetiresTheOriginalBeforeStartingACompanion()
    {
        var pair = PakFixture.Pair(5, FirstPayload, SecondPayload);
        var selected = new ArchiveEntry { Name = pair.Name, Size = pair.Primary.Length };
        var companion = new ArchiveEntry
        {
            Name = Path.GetFileName(PakArchive.GetPabPath(pair.Name)), Size = pair.Companion!.Length
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var primary = new NestedPkrCapturedInputStream(pair.Primary) { AfterRead = cancellation.Cancel };
        using var parent = new NestedMobileParentFileSystem([selected, companion], entry =>
        {
            Assert.Same(selected, entry);
            return primary;
        });

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => parent.TryOpenNested(selected, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, primary.ReleaseAttempts);
        Assert.Equal(1, parent.OpenCalls);
    }

    /// <summary>Failed original close remains terminal for admission and retries only through its retained explicit owner.</summary>
    /// <returns>Completion after the exact original cursor closes on one explicit retry.</returns>
    [Fact]
    public async Task FailedOriginalCloseRetainsAnExplicitRetryOwner()
    {
        var pair = PakFixture.Pair(5, FirstPayload, SecondPayload);
        var selected = new ArchiveEntry { Name = pair.Name, Size = pair.Primary.Length };
        using var primary = new NestedPkrCapturedInputStream(pair.Primary) { CloseFailures = 1 };
        using var parent = new NestedMobileParentFileSystem([selected], _ => primary);

        var failure = Assert.Throws<IOException>(() => parent.TryOpenNested(selected,
            TestContext.Current.CancellationToken));

        Assert.Same(primary.CloseFailure, failure);
        Assert.Equal(1, primary.ReleaseAttempts);
        var retirement = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await retirement.DisposeAsync();
        Assert.Equal(2, primary.ReleaseAttempts);
        Assert.Equal(1, parent.OpenCalls);
    }

    /// <summary>Malformed primary or Deflate companion data remains an ordinary null admission rather than a partly readable child.</summary>
    /// <param name="companion">Whether only the companion is corrupt while the primary is a valid original Deflate table.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MalformedDeflateInputsDoNotPublishChild(bool companion)
    {
        var pair = PakFixture.Pair(4, FirstPayload, SecondPayload);
        var malformed = new byte[64];
        malformed.AsSpan().Fill(255);
        var primary = companion ? pair.Primary : malformed;
        var data = companion ? malformed : pair.Companion!;
        using var parent = CreateParent(primary, data, pair.Name);

        Assert.Null(parent.TryOpenNested(parent.Entries[0], TestContext.Current.CancellationToken));
    }

    /// <summary>Creates an actual retained buffer parent whose reload returns the same original encoded carrier.</summary>
    /// <param name="primary">The original encoded primary; changes remain visible to later exact-occurrence reloads.</param>
    /// <param name="companion">The original encoded same-directory companion.</param>
    /// <param name="name">The original platform-qualified PAK name.</param>
    /// <param name="onReload">Optional observation when the existing parent reload callback is invoked.</param>
    /// <returns>The existing buffer backend with exact selected primary and companion ranges.</returns>
    private static BufferArchiveFileSystem CreateParent(byte[] primary, byte[] companion, string name, Action? onReload = null)
    {
        var carrier = new byte[primary.Length + companion.Length];
        primary.CopyTo(carrier, 0);
        companion.CopyTo(carrier, primary.Length);
        var selected = new ArchiveEntry { Name = name, Directory = "packages", Size = primary.Length };
        var sibling = new ArchiveEntry
        {
            Name = Path.GetFileName(PakArchive.GetPabPath(name)), Directory = selected.Directory,
            Offset = primary.Length, Size = companion.Length
        };
        return new BufferArchiveFileSystem(carrier, "outer.pre", "missing/outer.pre", ArchiveAssetType.Pre,
            0, [selected, sibling], null, () =>
            {
                onReload?.Invoke();
                primary.CopyTo(carrier, 0);
                companion.CopyTo(carrier, primary.Length);
                return carrier;
            }, null, null);
    }

    /// <summary>Encodes only the tiny resident companion-policy fixture with independently authored literal flag groups.</summary>
    /// <param name="raw">The existing independently authored raw resident PAK.</param>
    /// <returns>The original all-literal wrapper bytes.</returns>
    private static byte[] WrapLzss(byte[] raw)
    {
        using var output = new MemoryStream();
        for (var offset = 0; offset < raw.Length; offset += 8)
        {
            output.WriteByte(byte.MaxValue);
            output.Write(raw, offset, Math.Min(8, raw.Length - offset));
        }
        return output.ToArray();
    }

    /// <summary>Observes an existing weak buffer without borrowing or retaining its decoded byte array.</summary>
    /// <param name="archive">The actual parent or decoded child buffer backend.</param>
    /// <param name="field">The established primary or companion weak holder.</param>
    /// <returns>The exact existing weak reference used for collection or deterministic eviction.</returns>
    private static WeakReference<byte[]> GetWeakBuffer(BufferArchiveFileSystem archive, string field)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        return Assert.IsType<WeakReference<byte[]>>(typeof(BufferArchiveFileSystem).GetField(field, flags)!.GetValue(archive));
    }

    /// <summary>Checks the same exact member through requested arrays and independently owned snapshot cursors.</summary>
    /// <param name="archive">The real decoded-coordinate buffer backend.</param>
    /// <param name="entry">The original catalog occurrence.</param>
    /// <param name="expected">The independently authored payload.</param>
    /// <param name="token">The test-run token, independent of initial nesting admission.</param>
    /// <returns>Completion after the member and its EOF are observed.</returns>
    private static async Task AssertBothReadApisAsync(IArchiveFileSystem archive, ArchiveEntry entry, byte[] expected,
        CancellationToken token)
    {
        Assert.Equal(expected, archive.ReadEntry(entry));
        await using var input = archive.OpenRead(entry, token);
        var bytes = new byte[expected.Length];
        await input.ReadExactlyAsync(bytes, token);
        Assert.Equal(expected, bytes);
        Assert.Equal(0, await input.ReadAsync(new byte[1], token));
    }
}
