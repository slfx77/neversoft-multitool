// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     C4 and A2: a container file (a PSX) is entered to its members on activation, and what its members keep open is
///     registered after the source's scan completed, on the listing's own scope, which retires with the tree.
/// </summary>
public sealed class BrowseMembersTests
{
    /// <summary>A claimed file becomes a Container whose children are Members in the provider's order.</summary>
    [Fact]
    public async Task ClaimedFileBecomesContainerOfMembers()
    {
        var token = TestContext.Current.CancellationToken;
        var provider = new TestMembers(3);
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier(provider), token);
        var bits = tree.Find("Psx/Ps1/bits.psx")!;
        Assert.Same(provider, bits.MemberProvider);
        Assert.Null(tree.Find("readme.txt")!.MemberProvider);
        Assert.True(BrowseNavigation.OpensAsContainer(bits));
        Assert.False(BrowseNavigation.OpensAsArchive(bits));
        Assert.Equal(BrowseNodeKind.File, bits.Kind);

        await tree.Members.LoadAsync(bits, token);

        Assert.Equal(BrowseNodeKind.Container, bits.Kind);
        Assert.True(BrowseNavigation.CanShow(bits));
        Assert.False(BrowseNavigation.OpensAsContainer(bits));
        Assert.Equal(["tex0", "tex1", "tex2"], bits.Children.Select(static node => node.Name));
        Assert.Equal(["Psx/Ps1/bits.psx/tex0", "Psx/Ps1/bits.psx/tex1", "Psx/Ps1/bits.psx/tex2"],
            bits.Children.Select(static node => node.Path));
        for (var index = 0; index < bits.Children.Count; index++)
        {
            var member = bits.Children[index];
            Assert.Equal(BrowseNodeKind.Member, member.Kind);
            Assert.Equal(BrowseMedia.Texture, member.Media);
            Assert.Same(bits, member.Parent);
            var origin = Assert.IsType<MemberOrigin>(member.Origin);
            Assert.Same(bits, origin.Container);
            Assert.Equal(index, origin.Index);
            Assert.Equal(index, origin.Item);
            Assert.Same(member, tree.Find(member.Path));
        }

        Assert.Same(bits, Assert.Single(provider.Requests).Container);
    }

    /// <summary>
    ///     A2: the provider registers a resource long after the source's scan completed. The listing's own scope accepts
    ///     it, keeps it while a reader holds the scope's lease, and retires it with the tree.
    /// </summary>
    [Fact]
    public async Task ResourcesRegisteredAfterTheScanRetireWithTheTree()
    {
        var token = TestContext.Current.CancellationToken;
        var provider = new TestMembers(2);
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        // Disposed in the test; the second disposal at the end is the same task.
        await using var tree = await folder.LoadFolderTreeAsync(Classifier(provider), token);
        var items = tree.Find("Psx/Ps1/items2.psx")!;
        await tree.Members.LoadAsync(items, token);
        var probe = Assert.Single(provider.Registered);
        Assert.Equal(1, tree.Members.ScopeCount);
        Assert.Equal(0, probe.Disposals);

        var lease = BrowseAssetSources.AcquireLease(items.Children[0], tree);
        Assert.NotNull(lease);
        var disposal = tree.DisposeAsync().AsTask();
        Assert.Equal(0, probe.Disposals);
        await lease.DisposeAsync();
        await disposal;
        Assert.Equal(1, probe.Disposals);
        Assert.Equal(0, tree.Members.ScopeCount);
    }

    /// <summary>A claimed file with one member is not entered, says nothing, and retires what its listing opened.</summary>
    [Fact]
    public async Task FileWithOneMemberStaysAFile()
    {
        var token = TestContext.Current.CancellationToken;
        var provider = new TestMembers(1);
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier(provider), token);
        var bits = tree.Find("Psx/Ps1/bits.psx")!;
        await tree.Members.LoadAsync(bits, token);
        Assert.Equal(BrowseNodeKind.File, bits.Kind);
        Assert.Equal(BrowseChildState.Failed, bits.ChildState);
        Assert.Same(BrowseMemberLevels.NotAContainer, bits.FailureReason);
        Assert.False(BrowseNavigation.ReportsFailure(bits));
        Assert.False(BrowseNavigation.CanOpen(bits));
        Assert.Equal(0, tree.Members.ScopeCount);
        Assert.Equal(1, Assert.Single(provider.Registered).Disposals);
    }

    /// <summary>A provider error marks the file failed with its message, which is reported; its scope retires.</summary>
    [Fact]
    public async Task ProviderErrorIsReported()
    {
        var token = TestContext.Current.CancellationToken;
        var provider = new TestMembers(3) { Failure = new InvalidDataException("bad bank") };
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier(provider), token);
        var bits = tree.Find("Psx/Ps1/bits.psx")!;
        await tree.Members.LoadAsync(bits, token);
        Assert.Equal(BrowseNodeKind.File, bits.Kind);
        Assert.Equal(BrowseChildState.Failed, bits.ChildState);
        Assert.True(BrowseNavigation.ReportsFailure(bits));
        Assert.Equal(0, tree.Members.ScopeCount);
        Assert.Equal(1, Assert.Single(provider.Registered).Disposals);
    }

    /// <summary>A listed container is listed once; an unclaimed file cannot be listed.</summary>
    [Fact]
    public async Task ContainerIsListedOnce()
    {
        var token = TestContext.Current.CancellationToken;
        var provider = new TestMembers(2);
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier(provider), token);
        var bits = tree.Find("Psx/Ps1/bits.psx")!;
        await tree.Members.LoadAsync(bits, token);
        var children = bits.Children.ToArray();
        await tree.Members.LoadAsync(bits, token);
        Assert.Single(provider.Requests);
        Assert.Equal(children, bits.Children);
        await Assert.ThrowsAsync<ArgumentException>(() => tree.Members.LoadAsync(tree.Find("readme.txt")!, token));
    }

    /// <summary>
    ///     C4 and B2: a PSX keeps its picture route as a container and as a file; its members are pictures without
    ///     Contents of their own; a member's tile goes to the picture lane, the PSX's to the model lane once it exists.
    /// </summary>
    [Fact]
    public async Task ContainerAndMembersKeepTheirPreviewAndTiles()
    {
        var token = TestContext.Current.CancellationToken;
        var provider = new TestMembers(2);
        await using var folder = BrowseTestFolder.Create(BrowseTestFolder.Standard);
        await using var tree = await folder.LoadFolderTreeAsync(Classifier(provider), token);
        var bits = tree.Find("Psx/Ps1/bits.psx")!;
        BrowseMedia[] both = [FilesThumbnailLanes.Models, FilesThumbnailLanes.Pictures];
        BrowseMedia[] pictures = [FilesThumbnailLanes.Pictures];
        Assert.Equal(FilesPreviewSurface.Image, FilesPreviewRouting.Select(bits, IsImage));
        Assert.Equal(0, FilesThumbnailLanes.Select(bits, both));
        Assert.Equal(0, FilesThumbnailLanes.Select(bits, pictures));

        await tree.Members.LoadAsync(bits, token);
        var member = bits.Children[0];
        Assert.Equal(FilesPreviewSurface.Image, FilesPreviewRouting.Select(bits, IsImage));
        Assert.True(FilesPreviewRouting.HasContents(bits));
        Assert.Equal(FilesPreviewSurface.Image, FilesPreviewRouting.Select(member, IsImage));
        Assert.False(FilesPreviewRouting.HasContents(member));
        Assert.Equal(1, FilesThumbnailLanes.Select(member, both));
        Assert.Equal(0, FilesThumbnailLanes.Select(bits, both));
        Assert.Null(BrowseAssetSources.Create(member, tree));
        Assert.NotNull(BrowseAssetSources.Create(bits, tree));
        return;

        static bool IsImage(FilesPreviewSurface surface) => surface == FilesPreviewSurface.Image;
    }

    /// <summary>The classifier Files uses, with a texture rule for PSX names and the given provider.</summary>
    /// <param name="provider">The member provider.</param>
    /// <returns>The classifier.</returns>
    private static BrowseClassifier Classifier(IBrowseMemberProvider provider) =>
        new([static name => name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase)
            ? BrowseMedia.Texture
            : BrowseMedia.None], [provider]);

    /// <summary>A provider that lists a fixed number of textures and registers one resource per listing.</summary>
    /// <param name="count">How many members each listing returns.</param>
    private sealed class TestMembers(int count) : IBrowseMemberProvider
    {
        private readonly Lock _gate = new();

        /// <summary>Thrown by each listing after its resource was registered, when set.</summary>
        public Exception? Failure { get; init; }

        /// <summary>The resource of each listing, in order.</summary>
        public List<Probe> Registered { get; } = [];

        /// <summary>Each listing's request, in order.</summary>
        public List<BrowseMemberRequest> Requests { get; } = [];

        /// <inheritdoc />
        public bool Claims(string fileName, BrowseMedia media) =>
            fileName.EndsWith(".psx", StringComparison.OrdinalIgnoreCase);

        /// <inheritdoc />
        public IReadOnlyList<BrowseMemberRow> List(BrowseMemberRequest request, CancellationToken cancellationToken)
        {
            var probe = new Probe();
            // The source's scan completed when the folder was listed; only the listing's own lifetime accepts this.
            request.Lifetime.RegisterResource(probe);
            lock (_gate)
            {
                Registered.Add(probe);
                Requests.Add(request);
            }

            if (Failure is { } failure)
            {
                throw failure;
            }

            return [.. Enumerable.Range(0, count).Select(static index =>
                new BrowseMemberRow($"tex{index}", BrowseMedia.Texture, index))];
        }
    }

    /// <summary>A resource that counts its disposals.</summary>
    private sealed class Probe : IDisposable
    {
        private int _disposals;

        /// <summary>How often it was disposed.</summary>
        public int Disposals => Volatile.Read(ref _disposals);

        /// <inheritdoc />
        public void Dispose() => Interlocked.Increment(ref _disposals);
    }
}
