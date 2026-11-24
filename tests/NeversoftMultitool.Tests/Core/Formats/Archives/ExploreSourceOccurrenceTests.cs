using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks retained archive identity independently of names, opening order and mutable parser tables.</summary>
public sealed class ExploreSourceOccurrenceTests
{
    /// <summary>Both borrowing APIs preserve the source's captured root references after scan publication and table reordering.</summary>
    /// <param name="fileSystemFirst">Borrows the full filesystem instead of borrowing through the legacy backend API.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RootReferencesMatchOriginalSourceAfterPublication(bool fileSystemFirst)
    {
        var first = new ArchiveEntry { Name = "models/shared.ddm" };
        var second = new ArchiveEntry { Name = "models/shared.ddm" };
        var root = new IdentityArchive(first, second);
        await using var session = new BrowserSession();
        var source = CreateSource(root);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        await using var owner = new ExploreSourceLifetime(session.Current!);
        var backend = BorrowRoot(owner, fileSystemFirst);
        root.Table.Reverse();
        owner.CompleteScan();
        var firstAsset = new ArchiveAssetSource(backend, first);
        var secondAsset = new ArchiveAssetSource(backend, second);
        var firstReference = owner.GetReference(firstAsset);
        var secondReference = owner.GetReference(secondAsset);
        Assert.Equal(source.GetReference(firstAsset), firstReference);
        Assert.Equal(source.GetReference(secondAsset), secondReference);
        Assert.Equal("nmt-archive-entry-v1:00000000", firstReference.OccurrenceId);
        Assert.Equal("nmt-archive-entry-v1:00000001", secondReference.OccurrenceId);
        Assert.Equal(firstReference.Path, secondReference.Path);
        Assert.NotEqual(firstReference, secondReference);
    }

    /// <summary>Two identical ancestor paths and duplicate leaves remain distinct through mixed nested-opening APIs.</summary>
    /// <param name="fileSystemFirst">Selects the root borrowing and first nested-opening API.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedReferencesUseOriginalAncestorAndLeafOrdinals(bool fileSystemFirst)
    {
        var firstParent = new ArchiveEntry { Name = "packs/shared.pre" };
        var secondParent = new ArchiveEntry { Name = "packs/shared.pre" };
        var firstInside = new ArchiveEntry { Name = "more/inside.pre" };
        var secondInside = new ArchiveEntry { Name = "more/inside.pre" };
        var firstLeaf = new ArchiveEntry { Name = "images/model.ddm" };
        var duplicateLeaf = new ArchiveEntry { Name = "images/model.ddm" };
        var otherLeaf = new ArchiveEntry { Name = "images/model.ddm" };
        var root = new IdentityArchive(new ArchiveEntry { Name = "ignored.bin" }, firstParent, secondParent);
        var firstChild = new IdentityArchive(new ArchiveEntry { Name = "ignored.bin" }, firstInside);
        var secondChild = new IdentityArchive(new ArchiveEntry { Name = "ignored.bin" }, secondInside);
        var firstGrandchild = new IdentityArchive(firstLeaf, duplicateLeaf);
        var secondGrandchild = new IdentityArchive(otherLeaf);
        var children = new Dictionary<ArchiveEntry, IArchiveFileSystem>
        {
            [firstParent] = firstChild, [secondParent] = secondChild,
            [firstInside] = firstGrandchild, [secondInside] = secondGrandchild
        };
        await using var session = new BrowserSession();
        var source = CreateSource(root);
        await session.ReplaceAsync(source, TestContext.Current.CancellationToken);
        await using var owner = CreateOwner(session.Current!, children);
        var backend = BorrowRoot(owner, fileSystemFirst);
        // Reverse opening order so sequential registration IDs cannot satisfy the original-ordinal assertions.
        var secondBackend = OpenChild(owner, backend, secondParent, fileSystemFirst);
        var firstBackend = OpenChild(owner, backend, firstParent, fileSystemFirst);
        var secondGrandBackend = OpenChild(owner, secondBackend, secondInside, !fileSystemFirst);
        var firstGrandBackend = OpenChild(owner, firstBackend, firstInside, !fileSystemFirst);
        root.Table.Reverse();
        firstChild.Table.Reverse();
        firstGrandchild.Table.Reverse();
        owner.CompleteScan();
        var first = owner.GetReference(new ArchiveAssetSource(firstGrandBackend, firstLeaf));
        var duplicate = owner.GetReference(new ArchiveAssetSource(firstGrandBackend, duplicateLeaf));
        var other = owner.GetReference(new ArchiveAssetSource(secondGrandBackend, otherLeaf));
        Assert.Equal(source.Id, first.SourceId);
        Assert.Equal("packs/shared.pre/more/inside.pre/images/model.ddm", first.Path);
        Assert.Equal(first.Path, duplicate.Path);
        Assert.Equal(first.Path, other.Path);
        Assert.Equal("nmt-nested-archive-entry-v1:00000001/00000001/00000000", first.OccurrenceId);
        Assert.Equal("nmt-nested-archive-entry-v1:00000001/00000001/00000001", duplicate.OccurrenceId);
        Assert.Equal("nmt-nested-archive-entry-v1:00000002/00000001/00000000", other.OccurrenceId);
        Assert.Equal(3, new HashSet<AssetReference> { first, duplicate, other }.Count);
        await Assert.ThrowsAsync<FileNotFoundException>(async () =>
        {
            await using var unexpected = await source.OpenReadAsync(first, TestContext.Current.CancellationToken);
        });
    }

    /// <summary>A mutated ancestor or leaf cannot silently change the identity of a published source.</summary>
    /// <param name="mutateAncestor">Mutates the parent container name instead of the selected leaf name.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapturedAncestorAndLeafNamesMustRemainUnchanged(bool mutateAncestor)
    {
        var parent = new ArchiveEntry { Name = "shared.pre" };
        var leaf = new ArchiveEntry { Name = "model.ddm" };
        var root = new IdentityArchive(parent);
        var child = new IdentityArchive(leaf);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(CreateSource(root), TestContext.Current.CancellationToken);
        await using var owner = CreateOwner(session.Current!, new Dictionary<ArchiveEntry, IArchiveFileSystem> { [parent] = child });
        var backend = OpenChild(owner, BorrowRoot(owner, fileSystemFirst: false), parent, fileSystem: false);
        owner.CompleteScan();
        var asset = new ArchiveAssetSource(backend, leaf);
        var original = owner.GetReference(asset);
        var changed = mutateAncestor ? parent : leaf;
        var originalName = changed.Name;
        changed.Name = "replacement.bin";
        Assert.Throws<InvalidOperationException>(() => owner.GetReference(asset));
        changed.Name = originalName;
        Assert.Equal(original, owner.GetReference(asset));
    }

    /// <summary>Matching names or metadata cannot substitute a foreign filesystem, copied entry or ambiguous original object.</summary>
    [Fact]
    public async Task ForeignAndAmbiguousOccurrencesAreRejected()
    {
        var entry = new ArchiveEntry { Name = "model.ddm" };
        var ambiguous = new ArchiveEntry { Name = "repeated.ddm" };
        var root = new IdentityArchive(entry, ambiguous, ambiguous);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(CreateSource(root), TestContext.Current.CancellationToken);
        await using var owner = new ExploreSourceLifetime(session.Current!);
        var backend = BorrowRoot(owner, fileSystemFirst: true);
        owner.CompleteScan();
        using var foreignRoot = new IdentityArchive(entry);
        var foreignBackend = ArchiveAssetBackend.TryBorrowLegacy(foreignRoot)!;
        Assert.Throws<ArgumentException>(() => owner.GetReference(new ArchiveAssetSource(foreignBackend, entry)));
        Assert.Throws<ArgumentException>(() => owner.GetReference(new ArchiveAssetSource(backend,
            new ArchiveEntry { Name = entry.Name })));
        Assert.Throws<ArgumentException>(() => owner.GetReference(new ArchiveAssetSource(backend, ambiguous)));
    }

    /// <summary>A failed entry index leaves the opened child with the partial scan for cleanup.</summary>
    /// <param name="fileSystem">Whether the scan uses the full filesystem or the legacy archive backend.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnpublishedChildRetiresAfterItsEntryTableFails(bool fileSystem)
    {
        var entry = new ArchiveEntry { Name = "broken.pre" };
        var root = new IdentityArchive(entry);
        var failure = new IOException("Cannot read the child archive table.");
        var child = new IdentityArchive { EntryTableFailure = failure };
        await using var session = new BrowserSession();
        await session.ReplaceAsync(CreateSource(root), TestContext.Current.CancellationToken);
        await using var owner = CreateOwner(session.Current!, new() { [entry] = child });
        var backend = BorrowRoot(owner, fileSystem);

        Assert.Same(failure, Assert.Throws<IOException>(() => OpenChild(owner, backend, entry, fileSystem)));
        await session.DisposeAsync();
        Assert.Equal(0, root.DisposeCount);
        Assert.Equal(0, child.DisposeCount);
        await owner.DisposeAsync();
        Assert.Equal(1, child.DisposeCount);
        Assert.Equal(1, root.DisposeCount);
    }

    /// <summary>Presentation references retire with browsing while an already admitted job keeps its original input readable.</summary>
    /// <param name="disposeOwner">Closes owner admission directly instead of first replacing the browsing generation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RetiredPresentationCannotInvalidateAcceptedJobInput(bool disposeOwner)
    {
        var entry = new ArchiveEntry { Name = "model.ddm" };
        var root = new IdentityArchive(entry);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(CreateSource(root), TestContext.Current.CancellationToken);
        await using var owner = new ExploreSourceLifetime(session.Current!);
        var backend = BorrowRoot(owner, fileSystemFirst: false);
        owner.CompleteScan();
        var asset = new ArchiveAssetSource(backend, entry);
        Assert.NotNull(owner.GetReference(asset));
        await using var job = owner.AcquireLease();
        if (disposeOwner)
        {
            await owner.DisposeAsync();
            Assert.Throws<ObjectDisposedException>(() => owner.GetReference(asset));
        }
        else
        {
            await session.ReplaceAsync(new FolderAssetSource(Path.GetTempPath()), TestContext.Current.CancellationToken);
            Assert.Throws<OperationCanceledException>(() => owner.GetReference(asset));
            await owner.DisposeAsync();
        }
        await session.DisposeAsync();
        Assert.Equal(0, root.DisposeCount);
        Assert.Equal(new byte[] { 37 }, asset.ReadBytes());
        await job.DisposeAsync();
        Assert.Equal(1, root.DisposeCount);
    }

    /// <summary>Constructs a real Explore adapter over a synthetic filesystem without writing fixture payloads.</summary>
    /// <param name="root">The exact filesystem whose ownership transfers to the adapter.</param>
    /// <returns>The application source used by a real BrowserSession.</returns>
    private static ExploreArchiveSource CreateSource(IdentityArchive root) =>
        new(Path.Combine(Path.GetTempPath(), "nmt-occurrence-fixture.pre"), root);

    /// <summary>Injects only nested file opening while preserving the production source and ownership implementation.</summary>
    /// <param name="snapshot">The real source generation retained by the owner.</param>
    /// <param name="children">The child supplied by each exact original container entry.</param>
    /// <returns>The production lifetime with both nested-opening callbacks connected to the fixture.</returns>
    private static ExploreSourceLifetime CreateOwner(BrowserSnapshot snapshot,
        Dictionary<ArchiveEntry, IArchiveFileSystem> children) => new(snapshot,
        (_, entry) => ArchiveAssetBackend.TryBorrowLegacy(children[entry]),
        (_, entry) => children[entry]);

    /// <summary>Exercises both root borrowing paths without replacing the retained filesystem or its entry objects.</summary>
    /// <param name="owner">The production scan owner.</param>
    /// <param name="fileSystemFirst">Whether to borrow the full filesystem and wrap it instead of borrowing a backend.</param>
    /// <returns>A borrowed backend over the exact root.</returns>
    private static ArchiveAssetBackend BorrowRoot(ExploreSourceLifetime owner, bool fileSystemFirst)
    {
        if (fileSystemFirst)
        {
            var root = owner.BorrowFileSystem();
            Assert.NotNull(root);
            var backend = ArchiveAssetBackend.TryBorrowLegacy(root);
            Assert.NotNull(backend);
            return backend;
        }
        var legacy = owner.BorrowArchive();
        Assert.NotNull(legacy);
        return legacy;
    }

    /// <summary>Opens a child through one production overload and wraps filesystem-only results without changing identity.</summary>
    /// <param name="owner">The retained scan owner.</param>
    /// <param name="parent">The exact parent filesystem adapter.</param>
    /// <param name="entry">The original container entry.</param>
    /// <param name="fileSystem">Whether to use the full filesystem overload.</param>
    /// <returns>The retained child backend.</returns>
    private static ArchiveAssetBackend OpenChild(ExploreSourceLifetime owner, ArchiveAssetBackend parent,
        ArchiveEntry entry, bool fileSystem)
    {
        var child = fileSystem
            ? ArchiveAssetBackend.TryBorrowLegacy(owner.OpenNested(parent.FileSystem, entry,
                TestContext.Current.CancellationToken)!)
            : owner.OpenNested(parent, entry, TestContext.Current.CancellationToken);
        Assert.NotNull(child);
        return child;
    }

    /// <summary>Exposes mutable entry tables so ownership tests can distinguish captured identity from current list order.</summary>
    /// <param name="entries">The initial exact entry objects, including intentionally repeated names or objects.</param>
    private sealed class IdentityArchive(params ArchiveEntry[] entries) : IArchiveFileSystem
    {
        internal List<ArchiveEntry> Table { get; } = [.. entries];
        internal int DisposeCount { get; private set; }
        internal IOException? EntryTableFailure { get; init; }
        public string DisplayPath => "shared.pre";
        public string ContainerPath => "shared.pre";
        public ArchiveAssetType Type => ArchiveAssetType.Pre;
        public int NestingDepth => 0;
        public IArchiveFileSystem? Parent => null;
        public IReadOnlyList<ArchiveEntry> Entries => EntryTableFailure is { } error ? throw error : Table;

        /// <summary>Allows a retained job to prove the source has not yet retired.</summary>
        /// <param name="entry">The exact entry to read.</param>
        /// <returns>A bounded synthetic payload.</returns>
        public byte[] ReadEntry(ArchiveEntry entry)
        {
            ObjectDisposedException.ThrowIf(DisposeCount > 0, this);
            Assert.Contains(entry, Table);
            return [37];
        }

        /// <inheritdoc />
        public ArchiveEntry? FindByPath(string relativePath) => Table.Find(entry => entry.FullName == relativePath);

        /// <inheritdoc />
        public ArchiveEntry? FindByName(string basename) => Table.Find(entry => entry.Name == basename);

        /// <inheritdoc />
        public IReadOnlyList<ArchiveEntry> FindAllByName(string basename) => Table.FindAll(entry => entry.Name == basename);

        /// <inheritdoc />
        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry) => throw new NotSupportedException();

        /// <summary>Records when the real source/lease implementation finally releases this filesystem.</summary>
        public void Dispose() => DisposeCount++;
    }
}
