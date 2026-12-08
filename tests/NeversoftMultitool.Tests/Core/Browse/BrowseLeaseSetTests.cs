// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>The leases a thumbnail lane holds: one per place bytes come from, all released when the lane retires.</summary>
public sealed class BrowseLeaseSetTests
{
    /// <summary>Loose files share the source generation's lease; a folder is not held; disposal releases everything.</summary>
    [Fact]
    public async Task HoldsOneLeasePerScope()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var leases = new BrowseLeaseSet();
        Assert.True(leases.Hold(tree.Find("Rle/legal.rle")!, tree));
        Assert.True(leases.Hold(tree.Find("readme.txt")!, tree));
        Assert.True(leases.Hold(tree.Find("Rle/legal.rle")!, tree));
        Assert.Equal(1, leases.Count);
        Assert.False(leases.Hold(tree.Find("Rle")!, tree));
        Assert.False(leases.Hold(tree.Root, tree));

        await leases.DisposeAsync();

        Assert.Equal(0, leases.Count);
        Assert.False(leases.Hold(tree.Find("readme.txt")!, tree));
        await leases.DisposeAsync();
    }

    /// <summary>
    ///     A member's scope is held apart from the source's, and what its listing opened stays open while the set holds
    ///     it, even after the tree began to retire; releasing the set lets the scope retire.
    /// </summary>
    [Fact]
    public async Task HeldMemberScopeOutlivesTheTreeUntilReleased()
    {
        var token = TestContext.Current.CancellationToken;
        var resource = new CountingResource();
        var provider = new OneResourceMembers(resource);
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(new BrowseClassifier(null, [provider]), token);
        var bits = tree.Find("Psx/Ps1/bits.psx")!;
        await tree.Members.LoadAsync(bits, token);
        var leases = new BrowseLeaseSet();
        Assert.True(leases.Hold(bits.Children[0], tree));
        Assert.True(leases.Hold(bits.Children[1], tree));
        Assert.True(leases.Hold(bits, tree));
        Assert.Equal(2, leases.Count);

        var disposal = tree.DisposeAsync().AsTask();
        Assert.Equal(0, resource.Disposals);

        await leases.DisposeAsync();
        await disposal;
        Assert.Equal(1, resource.Disposals);
    }

    /// <summary>Lists two members of every PSX and registers one shared resource on the listing's lifetime.</summary>
    /// <param name="resource">The resource to register.</param>
    private sealed class OneResourceMembers(CountingResource resource) : IBrowseMemberProvider
    {
        /// <inheritdoc />
        public bool Claims(string fileName, BrowseMedia media) =>
            fileName.EndsWith(".psx", StringComparison.OrdinalIgnoreCase);

        /// <inheritdoc />
        public IReadOnlyList<BrowseMemberRow> List(BrowseMemberRequest request, CancellationToken cancellationToken)
        {
            request.Lifetime.RegisterResource(resource);
            return [new BrowseMemberRow("a", BrowseMedia.Texture, 0), new BrowseMemberRow("b", BrowseMedia.Texture, 1)];
        }
    }

    /// <summary>A resource that counts its disposals.</summary>
    private sealed class CountingResource : IDisposable
    {
        private int _disposals;

        /// <summary>How often it was disposed.</summary>
        public int Disposals => Volatile.Read(ref _disposals);

        /// <inheritdoc />
        public void Dispose() => Interlocked.Increment(ref _disposals);
    }
}
