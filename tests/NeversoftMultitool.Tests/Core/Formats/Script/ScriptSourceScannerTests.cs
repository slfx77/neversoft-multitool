using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Verifies script discovery against the original Explore source and its independently retained job inputs.</summary>
public sealed class ScriptSourceScannerTests
{
    /// <summary>A selected script is independent of malformed siblings and retains exact folder identity.</summary>
    [Fact]
    public async Task ScanFileParsesOnlyTheSelectedOriginalInput()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        var path = await fixture.WriteFileAsync("start.trg.n64", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        await fixture.WriteFileAsync("broken.trg", [0], token);
        await fixture.WriteFileAsync(Path.Combine("nested", "broken.trg"), [0], token);
        await using var session = new BrowserSession();
        var source = new FolderAssetSource(fixture.DirectoryPath);
        await session.ReplaceAsync(source, token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));

        var selected = ScriptSourceScanner.ScanFile(path, lifetime, token);

        Assert.Equal(new AssetReference(source.Id, "start.trg.n64"), selected.Reference);
        Assert.Equal(path, selected.Source.FileSystemPath);
        Assert.Equal(18L, selected.ByteLength);
        Assert.Equal(255, Assert.Single(ScriptAssetParser.ParseTrg(selected.Source, TestContext.Current.CancellationToken).Nodes).TypeId);
        await File.WriteAllBytesAsync(path, new byte[18], token);
        Assert.Throws<InvalidDataException>(() => ScriptAssetParser.ParseTrg(selected.Source, TestContext.Current.CancellationToken));
    }

    /// <summary>Single-file admission rejects a foreign parent, unsupported suffix and canceled generation.</summary>
    [Fact]
    public async Task ScanFileRejectsForeignUnsupportedAndCanceledInputs()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        var path = await fixture.WriteFileAsync("start.trg", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        Assert.Throws<ArgumentException>(() => ScriptSourceScanner.ScanFile(
            Path.Combine(fixture.DirectoryPath, "child", "start.trg"), lifetime, token));
        Assert.Throws<InvalidDataException>(() => ScriptSourceScanner.ScanFile(
            Path.Combine(fixture.DirectoryPath, "ignored.txt"), lifetime, token));
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        Assert.Throws<OperationCanceledException>(() => ScriptSourceScanner.ScanFile(path, lifetime, canceled.Token));
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        Assert.Throws<OperationCanceledException>(() => ScriptSourceScanner.ScanFile(path, lifetime, token));
    }

    /// <summary>Loose discovery preserves compound suffixes, relative identities and deferred reads before caller completion.</summary>
    [Fact]
    public async Task ScanDirectoryPreservesRelativeReferencesAndLeavesMetadataPhaseOpen()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        var qbPath = await fixture.WriteFileAsync(Path.Combine("scripts", "menu.SQB.NGC"), [7], token);
        await fixture.WriteFileAsync(Path.Combine("z", "aaa.qb"), [0], token);
        await fixture.WriteFileAsync(Path.Combine("a", "zzz.qb"), [0], token);
        await fixture.WriteFileAsync("start.trg.n64", ScriptSourceScannerFixture.BuildTerminatorTrg(), token);
        await fixture.WriteFileAsync("ignored.qb.tmp", [8], token);
        await fixture.WriteFileAsync("ignored.trg.n64.bak", [9], token);
        await fixture.WriteFileAsync("nested.pre", ScriptSourceScannerFixture.BuildPre(("hidden.qb", [0])), token);
        await using var session = new BrowserSession();
        var source = new FolderAssetSource(fixture.DirectoryPath);
        await session.ReplaceAsync(source, token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));

        var assets = ScriptSourceScanner.ScanDirectory(fixture.DirectoryPath, lifetime, token);

        Assert.Equal(4, assets.Count);
        Assert.Equal(["aaa.qb", "menu.SQB.NGC", "start.trg.n64", "zzz.qb"],
            assets.Select(static asset => asset.Source.EntryName).ToArray());
        var qb = Assert.Single(assets, static asset => asset.Source.EntryName == "menu.SQB.NGC");
        Assert.Equal(ScriptAssetKind.Qb, qb.Kind);
        var trg = Assert.Single(assets, static asset => asset.Kind == ScriptAssetKind.Trg);
        Assert.Equal(new AssetReference(source.Id, "scripts/menu.SQB.NGC"), qb.Reference);
        Assert.Equal("scripts/menu.SQB.NGC", qb.RelativePath.Replace('\\', '/'));
        Assert.Equal(qbPath, qb.Source.FileSystemPath);
        Assert.Equal(1L, qb.ByteLength);
        Assert.Equal(18L, trg.ByteLength);
        Assert.Equal(new AssetReference(source.Id, "start.trg.n64"), trg.Reference);
        Assert.Throws<InvalidOperationException>(() => lifetime.AcquireLease());

        // Discovery retains a source, so metadata sees bytes read after discovery rather than a buffered copy.
        await File.WriteAllBytesAsync(qbPath, new byte[] { 0 }, token);
        Assert.Equal(QbTokenType.EndOfFile, Assert.Single(ScriptAssetParser.ParseQb(qb.Source, TestContext.Current.CancellationToken).Tokens).Type);
        Assert.Equal(255, Assert.Single(ScriptAssetParser.ParseTrg(trg.Source, TestContext.Current.CancellationToken).Nodes).TypeId);
        lifetime.CompleteScan();
        await using var lease = lifetime.AcquireLease();
    }

    /// <summary>Every full filesystem family remains scannable even when the legacy backend intentionally excludes it.</summary>
    /// <param name="family">The independently authored root container family.</param>
    /// <param name="expectedType">The filesystem type required to prove the fixture opened successfully.</param>
    /// <param name="expectedCount">The number of actual script entries exposed by that family's naming rules.</param>
    [Theory]
    [InlineData("ddx", ArchiveAssetType.Ddx, 2)]
    [InlineData("bon", ArchiveAssetType.Bon, 0)]
    [InlineData("zip", ArchiveAssetType.Zip, 2)]
    [InlineData("cut", ArchiveAssetType.Cut, 1)]
    public async Task ScanArchiveBorrowsFullFilesystemFamilies(string family, ArchiveAssetType expectedType,
        int expectedCount)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        var path = await fixture.WriteFamilyAsync(family, token);
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var root = source.BorrowFileSystem();
        Assert.NotNull(root);
        Assert.Equal(expectedType, root.Type);
        Assert.Null(source.BorrowLegacyBackend());
        Assert.Same(root, lifetime.BorrowFileSystem());

        var assets = ScriptSourceScanner.ScanArchive(path, lifetime, token);

        Assert.Equal(expectedCount, assets.Count);
        AssertDisplayOrder(assets);
        foreach (var asset in assets)
        {
            var original = Assert.Single(root.Entries, entry => entry.FullName.Replace('\\', '/') == asset.Reference.Path);
            Assert.Equal(source.GetReference(root, original), asset.Reference);
            Assert.Equal(original.Size, asset.ByteLength);
            Assert.Equal(Path.GetFileName(path) + "::" + asset.Reference.Path,
                asset.RelativePath.Replace('\\', '/'));
            Assert.Null(asset.Source.FileSystemPath);
            if (asset.Kind == ScriptAssetKind.Qb)
            {
                Assert.Equal(QbTokenType.EndOfFile, Assert.Single(ScriptAssetParser.ParseQb(asset.Source, TestContext.Current.CancellationToken).Tokens).Type);
            }
            else
            {
                Assert.Equal(255, Assert.Single(ScriptAssetParser.ParseTrg(asset.Source, TestContext.Current.CancellationToken).Nodes).TypeId);
            }
        }
        if (family == "bon")
        {
            Assert.Equal("texture.qb.DDS", Assert.Single(root.Entries).Name);
        }
        Assert.Throws<InvalidOperationException>(() => lifetime.AcquireLease());
        lifetime.CompleteScan();
        await using var lease = lifetime.AcquireLease();
    }

    /// <summary>Equal root names and equal nested chains keep original occurrence order and bytes after browsing is replaced.</summary>
    [Fact]
    public async Task DuplicateOccurrencesSurviveReplacementUnderAdmittedJobLease()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token,
            ("ignored.txt", [9]),
            ("scripts/shared.qb", [11]),
            ("packs/shared.pre", ScriptSourceScannerFixture.BuildPre(
                ("scripts/nested.qb", [31]), ("scripts/nested.qb", [32]))),
            ("scripts/shared.qb", [21]),
            ("packs/shared.pre", ScriptSourceScannerFixture.BuildPre(
                ("scripts/nested.qb", [41]), ("scripts/nested.qb", [42]))));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var root = source.BorrowFileSystem();
        Assert.NotNull(root);
        var originals = root.Entries.ToArray();
        Assert.IsType<List<ArchiveEntry>>(root.Entries).Reverse();

        var assets = ScriptSourceScanner.ScanArchive(path, lifetime, token);

        Assert.Equal(6, assets.Count);
        Assert.All(assets, static asset => Assert.Equal(1L, asset.ByteLength));
        AssertDisplayOrder(assets);
        Assert.Equal(6, assets.Select(static asset => asset.Reference).Distinct().Count());
        Assert.All(assets, asset => Assert.Equal(source.Id, asset.Reference.SourceId));
        var direct = assets.Where(static asset => asset.Source.EntryName == "shared.qb").ToArray();
        Assert.Equal(2, direct.Length);
        Assert.Equal(source.GetReference(root, originals[1]), direct[0].Reference);
        Assert.Equal(source.GetReference(root, originals[3]), direct[1].Reference);
        Assert.Equal("nmt-archive-entry-v1:00000001", direct[0].Reference.OccurrenceId);
        Assert.Equal("nmt-archive-entry-v1:00000003", direct[1].Reference.OccurrenceId);
        var nested = assets.Where(static asset => asset.Source.EntryName == "nested.qb").ToArray();
        Assert.Equal(4, nested.Length);
        Assert.Single(nested.Select(static asset => asset.DisplayName).Distinct());
        Assert.Single(nested.Select(static asset => asset.RelativePath).Distinct());
        Assert.All(nested, static asset => Assert.NotNull(asset.Reference.OccurrenceId));
        Assert.Throws<InvalidOperationException>(() => lifetime.AcquireLease());
        lifetime.CompleteScan();
        await using var jobLease = lifetime.AcquireLease();

        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        Assert.True(lifetime.Snapshot.CancellationToken.IsCancellationRequested);
        Assert.Throws<OperationCanceledException>(() => lifetime.AcquireLease());
        await lifetime.DisposeAsync();

        Assert.Equal(new byte[] { 11 }, direct[0].Source.ReadBytes());
        Assert.Equal(new byte[] { 21 }, direct[1].Source.ReadBytes());
        Assert.Equal(new byte[] { 31, 32, 41, 42 },
            nested.Select(static asset => Assert.Single(asset.Source.ReadBytes())).ToArray());
        for (var index = 0; index < direct.Length; index++)
        {
            await using var stream = await source.OpenReadAsync(direct[index].Reference, token);
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, token);
            Assert.Equal(direct[index].Source.ReadBytes(), bytes.ToArray());
        }
        await jobLease.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
        Assert.Throws<ObjectDisposedException>(() => root.ReadEntry(originals[1]));
    }

    /// <summary>Nested discovery remains breadth first and never reads a candidate payload until metadata parsing requests it.</summary>
    [Fact]
    public async Task ScanArchivePreservesBreadthFirstDiscoveryWithoutMaterializingCandidates()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("a.pre", [1]), ("b.pre", [2]));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        var root = source.BorrowFileSystem();
        Assert.NotNull(root);
        var disposalOrder = new List<string>();
        using var first = new ScriptScannerObservedArchive("a.pre", root, disposalOrder,
            ("leaf.pre", []), ("z.qb", [0]));
        using var second = new ScriptScannerObservedArchive("b.pre", root, disposalOrder, ("A.qb", [0]));
        using var leaf = new ScriptScannerObservedArchive("leaf.pre", first, disposalOrder,
            ("start.trg", ScriptSourceScannerFixture.BuildTerminatorTrg()));
        var opened = new List<string>();
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current),
            static (parent, entry) => parent.TryOpenNested(entry),
            openNestedFileSystem: (IArchiveFileSystem parent, ArchiveEntry entry) =>
            {
                if (!entry.Name.EndsWith(".pre", StringComparison.Ordinal))
                {
                    return null;
                }
                opened.Add(parent.DisplayPath + "::" + entry.FullName);
                if (ReferenceEquals(parent, first))
                {
                    return leaf;
                }
                return entry.Name == "a.pre" ? first : second;
            });

        var assets = ScriptSourceScanner.ScanArchive(path, lifetime, token);

        Assert.Equal([first.DisplayPath, second.DisplayPath, leaf.DisplayPath], opened);
        Assert.Equal(3, assets.Count);
        AssertDisplayOrder(assets);
        Assert.Equal(0, first.ReadCount);
        Assert.Equal(0, second.ReadCount);
        Assert.Equal(0, leaf.ReadCount);
        Assert.Equal(18L, Assert.Single(assets, static asset => asset.Kind == ScriptAssetKind.Trg).ByteLength);
        Assert.All(assets.Where(static asset => asset.Kind == ScriptAssetKind.Qb),
            static asset => Assert.Equal(1L, asset.ByteLength));
        foreach (var asset in assets.Where(static asset => asset.Kind == ScriptAssetKind.Qb))
        {
            Assert.Equal(QbTokenType.EndOfFile, Assert.Single(ScriptAssetParser.ParseQb(asset.Source, TestContext.Current.CancellationToken).Tokens).Type);
        }
        Assert.Equal(255, Assert.Single(ScriptAssetParser.ParseTrg(
            Assert.Single(assets, static asset => asset.Kind == ScriptAssetKind.Trg).Source,
            TestContext.Current.CancellationToken).Nodes).TypeId);
        Assert.Equal(1, first.ReadCount);
        Assert.Equal(1, second.ReadCount);
        Assert.Equal(1, leaf.ReadCount);
        Assert.Throws<InvalidOperationException>(() => lifetime.AcquireLease());
        lifetime.CompleteScan();
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        await lifetime.DisposeAsync();
        Assert.Equal([leaf.DisplayPath, second.DisplayPath, first.DisplayPath], disposalOrder);
        Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
    }

    /// <summary>A child returned at the cancellation boundary remains owned until the partial scan retires it.</summary>
    [Fact]
    public async Task CancellationAfterNestedOpenRetainsChildForPartialScanCleanup()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("child.pre", [1]));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        var root = source.BorrowFileSystem();
        Assert.NotNull(root);
        var disposalOrder = new List<string>();
        using var child = new ScriptScannerObservedArchive("child.pre", root, disposalOrder, ("menu.qb", [0]));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current),
            static (parent, entry) => parent.TryOpenNested(entry),
            openNestedFileSystem: (IArchiveFileSystem _, ArchiveEntry _) =>
            {
                cancellation.Cancel();
                return child;
            });

        Assert.Throws<OperationCanceledException>(() => ScriptSourceScanner.ScanArchive(path, lifetime, cancellation.Token));

        Assert.False(child.IsDisposed);
        Assert.Equal(0, child.ReadCount);
        Assert.Empty(disposalOrder);
        Assert.Throws<InvalidOperationException>(() => lifetime.AcquireLease());
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        await lifetime.DisposeAsync();
        Assert.True(child.IsDisposed);
        Assert.Equal(child.DisplayPath, Assert.Single(disposalOrder));
        Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
    }

    /// <summary>Source, filesystem and entry guards reject lookalikes without transferring any foreign ownership.</summary>
    [Fact]
    public async Task ScannerAndReferencesRejectForeignPathsFilesystemsAndEntryObjects()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token,
            ("child.pre", ScriptSourceScannerFixture.BuildPre(("menu.qb", [0]))));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var root = lifetime.BorrowFileSystem();
        Assert.NotNull(root);
        await using var foreignSource = new ExploreArchiveSource(path);
        var foreign = foreignSource.BorrowFileSystem();
        Assert.NotNull(foreign);
        var original = Assert.Single(root.Entries);
        var copy = new ArchiveEntry { Name = original.Name, Directory = original.Directory, Size = original.Size,
            Offset = original.Offset };

        Assert.Throws<ArgumentException>(() => ScriptSourceScanner.ScanArchive(path + ".other", lifetime, token));
        Assert.Throws<ArgumentException>(() => ScriptSourceScanner.ScanDirectory(fixture.DirectoryPath, lifetime, token));
        Assert.Throws<ArgumentException>(() => source.GetReference(foreign, original));
        Assert.Throws<ArgumentException>(() => source.GetReference(root, copy));
        Assert.Throws<ArgumentException>(() => lifetime.OpenNested(foreign, Assert.Single(foreign.Entries), token));
        Assert.Throws<ArgumentException>(() => lifetime.OpenNested(root, copy, token));
        Assert.Single(ScriptSourceScanner.ScanArchive(path, lifetime, token));
        lifetime.CompleteScan();
        Assert.Throws<InvalidOperationException>(() => lifetime.OpenNested(root, original, token));
        Assert.Same(foreign, foreignSource.BorrowFileSystem());
        Assert.Equal(ScriptSourceScannerFixture.BuildPre(("menu.qb", [0])),
            foreign.ReadEntry(Assert.Single(foreign.Entries)));
    }

    /// <summary>Cancellation before discovery prevents every nested open while leaving cleanup with the caller.</summary>
    [Fact]
    public async Task AlreadyCanceledScanDoesNotOpenNestedArchives()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("child.pre", [1]));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        var opens = 0;
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current),
            static (parent, entry) => parent.TryOpenNested(entry),
            openNestedFileSystem: (IArchiveFileSystem _, ArchiveEntry _) =>
            {
                opens++;
                return null;
            });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await cancellation.CancelAsync();

        Assert.Throws<OperationCanceledException>(() => ScriptSourceScanner.ScanArchive(path, lifetime, cancellation.Token));

        Assert.Equal(0, opens);
        Assert.NotNull(source.BorrowFileSystem());
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        Assert.Throws<OperationCanceledException>(() => ScriptSourceScanner.ScanArchive(path, lifetime, token));
        await lifetime.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => source.BorrowFileSystem());
    }

    /// <summary>Missing loose metadata and legacy four-argument records retain explicit unknown lengths without payload access.</summary>
    [Fact]
    public async Task MissingFileMetadataRemainsUnknownAndCapturedLengthsDoNotChange()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        var path = await fixture.WriteFileAsync("known.qb", [1, 2, 3], token);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var captured = ScriptSourceScanner.ScanFile(path, lifetime, token);
        var missing = ScriptSourceScanner.ScanFile(Path.Combine(fixture.DirectoryPath, "absent.qb"), lifetime, token);
        var legacy = new ScriptScanAsset(captured.Source, captured.Kind, captured.Reference, captured.RelativePath);
        Assert.Null(missing.ByteLength);
        Assert.Null(legacy.ByteLength);
        await File.WriteAllBytesAsync(path, [4], token);
        Assert.Equal(3L, captured.ByteLength);
    }

    /// <summary>Checks the catalog's case-insensitive display order with its ordinal case-sensitive tie breaker.</summary>
    private static void AssertDisplayOrder(IReadOnlyList<ScriptScanAsset> assets)
    {
        var names = assets.Select(static asset => asset.DisplayName).ToArray();
        Assert.Equal(names.OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static name => name, StringComparer.Ordinal), names);
        Assert.All(assets, static asset => Assert.Equal(asset.Source.DisplayName, asset.DisplayName));
    }
}
