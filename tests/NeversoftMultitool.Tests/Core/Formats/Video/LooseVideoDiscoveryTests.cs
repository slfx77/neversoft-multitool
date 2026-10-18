using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises the production portable loose-video scanner without controls, codecs, corpus walks or encoders.</summary>
public sealed class LooseVideoDiscoveryTests
{
    /// <summary>A canceled filesystem request takes precedence over opening an absent directory.</summary>
    [Fact]
    public void PreCanceledFilesystemDiscoveryDoesNotOpenTheRoot()
    {
        var root = NewRoot();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            LooseVideoDiscovery.FindVideoFiles(root, cancellation.Token).ToArray());

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.False(Directory.Exists(root));
    }

    /// <summary>Both borrowed production entry points reject cancellation before advancing any candidate.</summary>
    /// <param name="ordered">Whether to include the production deduplication and ordering route.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCanceledBorrowedDiscoveryDoesNotAdvance(bool ordered)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        var advances = 0;
        var disposed = false;
        var files = Observe(["must-not-open.vid"], () => advances++, () => disposed = true);

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var found = ordered
                ? LooseVideoDiscovery.FindVideoFiles(NewRoot(), files, cancellation.Token)
                : LooseVideoDiscovery.EnumerateVideoFiles(files, cancellation.Token);
            _ = found.ToArray();
        });

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(0, advances);
        Assert.False(disposed);
    }

    /// <summary>Cancellation during an actual source advancement wins over its returned path or end marker.</summary>
    /// <param name="hasCandidate">Whether the canceled advancement returns a path instead of ending the source.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringAdvanceStopsAndRetiresTheIterator(bool hasCandidate)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var advances = 0;
        var disposed = false;
        var files = Observe(hasCandidate ? ["must-not-open.vid"] : [],
            () => { advances++; cancellation.Cancel(); }, () => disposed = true);

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            LooseVideoDiscovery.EnumerateVideoFiles(files, cancellation.Token).ToArray());

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, advances);
        Assert.True(disposed);
    }

    /// <summary>A canceled resumed iterator retires its paused source without requesting the next file.</summary>
    [Fact]
    public void CancellationAfterAcceptedYieldDoesNotAdvanceAgain()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var advances = 0;
        var disposed = false;
        var files = Observe(["first.bik", "must-not-open.vid"], () => advances++, () => disposed = true);
        using var found = LooseVideoDiscovery.EnumerateVideoFiles(files, cancellation.Token).GetEnumerator();
        Assert.True(found.MoveNext());
        Assert.Equal("first.bik", found.Current);
        cancellation.Cancel();

        var error = Assert.ThrowsAny<OperationCanceledException>(() => found.MoveNext());

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal(1, advances);
        Assert.True(disposed);
    }

    /// <summary>An uncanceled source failure keeps its original exception instead of becoming empty discovery.</summary>
    [Fact]
    public void EnumerationFailureRetainsItsOriginalException()
    {
        var expected = new IOException("Synthetic directory advancement failure.");
        var disposed = false;
        var files = Observe(["must-not-open.vid"], () => throw expected, () => disposed = true);

        var actual = Assert.Throws<IOException>(() =>
            LooseVideoDiscovery.FindVideoFiles(NewRoot(), files, TestContext.Current.CancellationToken).ToArray());

        Assert.Same(expected, actual);
        Assert.True(disposed);
    }

    /// <summary>The production ordered route deduplicates overlapping case variants while retaining the first path spelling.</summary>
    [Fact]
    public void BorrowedDiscoveryRetainsOriginalDeduplicationAndRelativeOrdering()
    {
        var root = NewRoot();
        var first = Path.Combine(root, "A", "first.bik");
        var second = Path.Combine(root, "z", "second.bik");
        var advances = 0;
        var disposed = false;
        var files = Observe([second, first, Path.Combine(root, "a", "FIRST.BIK"), second],
            () => advances++, () => disposed = true);

        var found = LooseVideoDiscovery.FindVideoFiles(root, files, TestContext.Current.CancellationToken).ToArray();

        Assert.Equal([first, second], found);
        Assert.Equal(5, advances);
        Assert.True(disposed);
        Assert.False(Directory.Exists(root));
    }

    /// <summary>The real recursive route preserves the independently stated original suffix and content decisions.</summary>
    [Fact]
    public void NestedFilesystemDiscoveryPreservesMixedFormatMembershipAndOrder()
    {
        var root = NewRoot();
        var directories = new[] { root, Path.Combine(root, "a"), Path.Combine(root, "z") };
        var written = new List<string>();
        var ownsRoot = false;
        try
        {
            Assert.False(Directory.Exists(root));
            Directory.CreateDirectory(root);
            ownsRoot = true;
            Directory.CreateDirectory(directories[1]);
            Directory.CreateDirectory(directories[2]);
            byte[] mpeg = [0, 0, 1, 0xBA, 0x21, 0, 1, 0, 1, 0x80, 0, 3];
            byte[] bink = [0x42, 0x49, 0x4B, 0x69];
            var psmf = new byte[32];
            "PSMF"u8.CopyTo(psmf);
            BinaryPrimitives.WriteUInt32BigEndian(psmf.AsSpan(8), 16);
            BinaryPrimitives.WriteUInt32BigEndian(psmf.AsSpan(12), 16);
            var fixtures = new (string Path, byte[] Bytes)[]
            {
                ("z/plain.bik", []), ("a/mpeg.sfd", mpeg), ("a/mpeg.pss", mpeg),
                ("a/bink.bik.xen", bink), ("a/fake.bik.xen", new byte[16]),
                ("a/bink.tgr", bink), ("a/fake.tgr", new byte[16]),
                ("z/psmf.pmf", psmf), ("z/fake.pmf", new byte[32]),
                ("z/music.smo", SmoFixture()), ("z/fake.smo", bink),
                ("z/clip.vid", Vid1VideoTestBuilder.CreateVideoVid1(16, 16, 30, 1)),
                ("z/bad.vid", new byte[32]), ("a/stream.str", new byte[16]),
                ("a/bank.str", [65, 70, 83, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
                ("a/short.str", new byte[15]), ("z/text.sfd", new byte[32]), ("z/text.txt", new byte[16])
            };
            foreach (var fixture in fixtures)
            {
                var path = Path.Combine(root, fixture.Path.Replace('/', Path.DirectorySeparatorChar));
                written.Add(path);
                File.WriteAllBytes(path, fixture.Bytes);
            }
            string[] expected = ["a/bink.bik.xen", "a/bink.tgr", "a/mpeg.pss", "a/mpeg.sfd", "a/stream.str",
                "z/clip.vid", "z/music.smo", "z/plain.bik", "z/psmf.pmf"];

            var actual = LooseVideoDiscovery.FindVideoFiles(root, TestContext.Current.CancellationToken)
                .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')).ToArray();

            Assert.Equal(expected, actual);
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
#pragma warning disable xUnit1051 // This compatibility assertion must invoke the original no-token discovery signature.
            Assert.Equal(actual, LooseVideoDiscovery.FindVideoFiles(root)
                .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')).ToArray());
#pragma warning restore xUnit1051
        }
        finally
        {
            if (ownsRoot)
            {
                foreach (var path in written)
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
                foreach (var directory in directories.Reverse())
                {
                    if (Directory.Exists(directory))
                    {
                        Directory.Delete(directory, recursive: false);
                    }
                }
            }
        }
    }

    /// <summary>Uncanceled missing directories retain the original filesystem failure through both compatible signatures.</summary>
    /// <param name="withToken">Whether to call the token-bearing overload.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingDirectoryKeepsDefaultFailureBehavior(bool withToken)
    {
        var root = NewRoot();

        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
#pragma warning disable xUnit1051 // The false arm deliberately verifies the original no-token discovery failure contract.
        Assert.Throws<DirectoryNotFoundException>(() =>
            (withToken ? LooseVideoDiscovery.FindVideoFiles(root, TestContext.Current.CancellationToken)
                : LooseVideoDiscovery.FindVideoFiles(root)).ToArray());
#pragma warning restore xUnit1051

        Assert.False(Directory.Exists(root));
    }

    /// <summary>Resolves a unique test-owned path without creating a directory or accessing a corpus.</summary>
    /// <returns>An absolute path beneath repository TestOutput.</returns>
    private static string NewRoot() => Path.GetFullPath(Path.Combine("TestOutput", $"nmt-loose-video-{Guid.NewGuid():N}"));

    /// <summary>Observes each borrowed iterator advancement and its existing disposal boundary.</summary>
    /// <param name="paths">A tiny original path sequence, with no filesystem implementation.</param>
    /// <param name="advance">The callback before each returned path and the final end marker.</param>
    /// <param name="dispose">The callback when the source iterator retires.</param>
    /// <returns>The observed candidate iterator; production remains responsible for all format decisions.</returns>
    private static IEnumerable<string> Observe(IReadOnlyList<string> paths, Action advance, Action dispose)
    {
        try
        {
            foreach (var path in paths)
            {
                advance();
                yield return path;
            }
            advance();
        }
        finally
        {
            dispose();
        }
    }

    /// <summary>Constructs the small declared THPS4-PC SMO profile independently of the production gate.</summary>
    /// <returns>One complete 128-byte synthetic carrier with a four-frame index.</returns>
    private static byte[] SmoFixture()
    {
        var data = new byte[128];
        "BIKi"u8.CopyTo(data);
        foreach (var field in new (int Offset, uint Value)[]
        {
            (4, 120), (8, 4), (12, 16), (16, 4), (20, 4), (24, 4), (28, 15), (32, 1),
            (40, 1), (44, 4096), (56, 77), (60, 88), (64, 100), (68, 112), (72, 128)
        })
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(field.Offset), field.Value);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(48), 48_000);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(50), 0x7000);
        return data;
    }
}
