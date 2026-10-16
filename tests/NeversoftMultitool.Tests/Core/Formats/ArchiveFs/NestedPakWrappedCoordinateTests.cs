// SPDX-License-Identifier: 0BSD

using System.Reflection;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using PakFixture = NeversoftMultitool.Tests.Core.Formats.Archives.PakRetainedArchiveFixture;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Exercises legacy LZSS weak coordinates and malformed Deflate admission without changing codec interpretation.</summary>
public sealed class NestedPakWrappedCoordinateTests
{
    private static readonly byte[] FirstPayload = [11, 23, 37, 41, 53];
    private static readonly byte[] SecondPayload = [67, 71, 83, 97, 101, 113];

    /// <summary>LZSS primary/PAB arrays can collect and reload from original parent callbacks while both read APIs retain exact bytes.</summary>
    /// <param name="layout">The existing all-literal LZSS wrapper, which retains its original array policy.</param>
    /// <returns>Completion after a prepared member also survives both filesystem retirements.</returns>
    [Theory]
    [InlineData(5)]
    public async Task WeakCoordinatesReloadFromOriginalParentAndKeepIndependentMembers(int layout)
    {
        var token = TestContext.Current.CancellationToken;
        var pair = PakFixture.Pair(layout, FirstPayload, SecondPayload);
        var reloads = 0;
        using var parent = CreateParent(pair.Primary, pair.Companion!, pair.Name, () => reloads++);
        using var opened = parent.TryOpenNested(parent.Entries[0], token);
        var child = Assert.IsType<BufferArchiveFileSystem>(opened);
        var primary = GetWeakBuffer(child, "_buffer");
        var companion = GetWeakBuffer(child, "_companion");
        var original = GetWeakBuffer(parent, "_buffer");
        Assert.Equal(0, reloads);

        CollectUnreferencedCoordinates();

        Assert.False(primary.TryGetTarget(out _));
        Assert.False(companion.TryGetTarget(out _));
        original.SetTarget(null!);
        await AssertBothReadApisAsync(child, child.Entries[0], FirstPayload, token);
        await AssertBothReadApisAsync(child, child.Entries[1], SecondPayload, token);
        Assert.Equal(1, reloads);
        GetWeakBuffer(child, "_buffer").SetTarget(null!);
        GetWeakBuffer(child, "_companion").SetTarget(null!);
        GetWeakBuffer(parent, "_buffer").SetTarget(null!);
        await AssertBothReadApisAsync(child, child.Entries[1], SecondPayload, token);
        await AssertBothReadApisAsync(child, child.Entries[0], FirstPayload, token);
        Assert.Equal(2, reloads);
        await using var member = child.OpenRead(child.Entries[1], token);
        child.Dispose();
        parent.Dispose();
        var bytes = new byte[SecondPayload.Length];
        await member.ReadExactlyAsync(bytes, token);
        Assert.Equal(SecondPayload, bytes);
        Assert.Equal(0, await member.ReadAsync(new byte[1], token));
    }

    /// <summary>A reloaded original primary cannot silently switch from its admitted wrapper codec to unrelated raw bytes.</summary>
    [Fact]
    public void PrimaryReloadRetainsCapturedWrapperInterpretation()
    {
        var pair = PakFixture.Pair(5, FirstPayload, SecondPayload);
        var reloads = 0;
        using var parent = CreateParent(pair.Primary, pair.Companion!, pair.Name, () => reloads++);
        using var opened = parent.TryOpenNested(parent.Entries[0], TestContext.Current.CancellationToken);
        var child = Assert.IsType<BufferArchiveFileSystem>(opened);
        GetWeakBuffer(child, "_buffer").SetTarget(null!);
        GetWeakBuffer(parent, "_buffer").SetTarget(null!);
        pair.Primary.AsSpan().Clear();

        var failure = Assert.Throws<InvalidDataException>(() => child.ReadEntry(child.Entries[0]));

        Assert.Equal("PAK reload no longer matches its captured wrapper interpretation.", failure.Message);
        Assert.Equal(1, reloads);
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

    /// <summary>Observes an existing weak buffer without borrowing or retaining its decoded byte array.</summary>
    /// <param name="archive">The actual parent or decoded child buffer backend.</param>
    /// <param name="field">The established primary or companion weak holder.</param>
    /// <returns>The exact existing weak reference used for collection or deterministic eviction.</returns>
    private static WeakReference<byte[]> GetWeakBuffer(BufferArchiveFileSystem archive, string field)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        return Assert.IsType<WeakReference<byte[]>>(typeof(BufferArchiveFileSystem).GetField(field, flags)!.GetValue(archive));
    }

    /// <summary>Completes the same test-only collection policy used by existing physical wrapped PAK tests.</summary>
    private static void CollectUnreferencedCoordinates()
    {
#pragma warning disable S1215 // This test must prove decoded arrays are not strongly pinned by original reload callbacks.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
#pragma warning restore S1215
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
