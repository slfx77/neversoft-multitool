using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Checks bounded original script Contents, exact archive occurrences and source-last retirement.</summary>
public sealed class ScriptContentReaderTests
{
    /// <summary>Root and duplicate nested scripts retain exact bytes and search offsets under their original archive lifetime.</summary>
    [Fact]
    public async Task NestedDuplicateReadersUseCapturedOccurrencesAndRetainOriginalArchives()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("same.qb", "root"u8.ToArray()),
            ("child.pre", ScriptSourceScannerFixture.BuildPre(
                ("same.qb", "first MATCH"u8.ToArray()), ("same.qb", "second MATCH"u8.ToArray()))));
        await using var session = new BrowserSession();
        var source = new ExploreArchiveSource(path);
        await session.ReplaceAsync(source, token);
        await using var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        var assets = ScriptSourceScanner.ScanArchive(path, lifetime, token);
        lifetime.CompleteScan();
        var readers = new List<AssetContentReader>();
        try
        {
            foreach (var asset in assets)
            {
                Assert.NotNull(asset.ByteLength);
                readers.Add(await ScriptContentReaderFactory.CreateAsync(asset.Source, asset.Reference,
                    asset.ByteLength.Value, lifetime));
            }
            Assert.Equal(3, readers.Count);
            Assert.Equal(3, readers.Select(static reader => reader.Reference).Distinct().Count());
            var pages = new List<string>();
            foreach (var reader in readers)
            {
                var page = await reader.ReadAsync(0, 32, token);
                var text = Encoding.ASCII.GetString(page.Bytes.Span);
                pages.Add(text);
                var match = await reader.FindAsync("MATCH"u8.ToArray(), 0, token);
                Assert.Equal(text.Contains("MATCH", StringComparison.Ordinal) ? text.IndexOf("MATCH", StringComparison.Ordinal) : (long?)null,
                    match);
            }
            Assert.Contains("root", pages);
            Assert.Contains("first MATCH", pages);
            Assert.Contains("second MATCH", pages);
            await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
            await lifetime.DisposeAsync();
            Assert.NotNull(source.BorrowFileSystem());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readers[0].ReadAsync(0, 1, token));
            foreach (var reader in readers)
            {
                await RetireAsync(reader);
            }
            Assert.Throws<ObjectDisposedException>(() => { source.BorrowFileSystem(); });
        }
        finally
        {
            foreach (var reader in readers)
            {
                await RetireAsync(reader);
            }
        }
    }

    /// <summary>Fragmented forward inputs use bounded pages and replay through the same source without invoking ReadBytes.</summary>
    [Fact]
    public async Task ForwardContentsReadsAndSearchesWithoutWholePayloadFallback()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        await using var session = new BrowserSession();
        await using var lifetime = await CreateLifetimeAsync(session, fixture.DirectoryPath);
        var bytes = new byte[140_000];
        "ABABAC"u8.CopyTo(bytes.AsSpan(65_533));
        var streams = new List<ScriptParserObservedStream>();
        using var source = new WavePassThroughTestSource("original.qb", () =>
        {
            var stream = new ScriptParserObservedStream(bytes, seekable: false, maximumRead: 97);
            streams.Add(stream);
            return stream;
        });
        var reference = new AssetReference(lifetime.Snapshot.Source.Id, "nested.pre::original.qb", "original:7/12");
        await using var reader = await ScriptContentReaderFactory.CreateAsync(source, reference, bytes.Length, lifetime);
        Assert.Equal(0, source.Opens);
        Assert.Equal(65_533L, await reader.FindAsync("ABABAC"u8.ToArray(), 0, token));
        var page = await reader.ReadAsync(65_533, 6, token);
        Assert.Equal("ABABAC"u8.ToArray(), page.Bytes.ToArray());
        Assert.Equal(2, source.Opens);
        Assert.True(streams[0].IsDisposed);
        Assert.All(streams, static stream => Assert.InRange(stream.MaximumRequested, 1, AssetContentReader.MaximumReadBytes));
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
    }

    /// <summary>Invalid length and foreign identities acquire no hidden input lease and never open a source.</summary>
    [Fact]
    public async Task InvalidAdmissionDoesNotRetainTheSource()
    {
        using var fixture = new ScriptSourceScannerFixture();
        await using var session = new BrowserSession();
        var order = new List<string>();
        var resource = new MeshRetirementTestOwner("source", order);
        await using var lifetime = await CreateLifetimeAsync(session, fixture.DirectoryPath, resource);
        using var source = new WavePassThroughTestSource("original.qb", () => throw new IOException("Must not open."));
        var reference = new AssetReference(lifetime.Snapshot.Source.Id, "original.qb");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            ScriptContentReaderFactory.CreateAsync(source, reference, -1, lifetime));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ScriptContentReaderFactory.CreateAsync(source, new AssetReference("foreign", "original.qb"), 1, lifetime));
        await lifetime.DisposeAsync();
        Assert.Equal(1, resource.Attempts);
        Assert.Equal("source", Assert.Single(order));
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Replacement cancels a held off-thread opening, but reader retirement waits for its cursor before releasing the source.</summary>
    [Fact]
    public async Task SourceReplacementDrainsAnAdmittedOpeningBeforeRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        await using var session = new BrowserSession();
        var order = new List<string>();
        var resource = new MeshRetirementTestOwner("source", order);
        await using var lifetime = await CreateLifetimeAsync(session, fixture.DirectoryPath, resource);
        using var release = new ManualResetEventSlim();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cursor = new AudioRetirementTestStream([1, 2, 3]);
        using var source = new WavePassThroughTestSource("held.qb", () =>
        {
            opened.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5), token))
            {
                throw new TimeoutException("The held script opening did not drain.");
            }
            return cursor;
        });
        var reference = new AssetReference(lifetime.Snapshot.Source.Id, "held.qb");
        await using var reader = await ScriptContentReaderFactory.CreateAsync(source, reference, 3, lifetime);
        var pending = reader.ReadAsync(0, 1, token);
        try
        {
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
            await lifetime.DisposeAsync();
            var retirement = RetireAsync(reader);
            Assert.False(retirement.IsCompleted);
            Assert.False(pending.IsCompleted);
            Assert.Equal(0, resource.Attempts);
            release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            await retirement.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(cursor.Closed);
            Assert.Equal(1, cursor.DisposeAttempts);
            Assert.Equal("source", Assert.Single(order));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ScriptContentReaderFactory.CreateAsync(source, reference, 3, lifetime));
            Assert.Equal(1, source.Opens);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>Known failed-open snapshots stay ahead of the source lease and block another cursor until cleanup succeeds.</summary>
    /// <param name="marker">An actual archive backend's existing retained-input marker.</param>
    [Theory]
    [InlineData("SeekableInputSnapshot.InputRetirement")]
    [InlineData("PreEntrySnapshot.EncodedInputRetirement")]
    [InlineData("PreEntrySnapshot.DecodedInputRetirement")]
    public async Task FailedOpenRetainsItsSnapshotBeforeAnotherOpenAndSourceRelease(string marker)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        await using var session = new BrowserSession();
        var order = new List<string>();
        var resource = new MeshRetirementTestOwner("source", order);
        var snapshot = new MeshRetirementTestOwner("snapshot", order, failures: 1);
        await using var lifetime = await CreateLifetimeAsync(session, fixture.DirectoryPath, resource);
        var failure = new IOException("Original snapshot preparation failed.");
        failure.Data[marker] = snapshot;
        var opens = 0;
        using var source = new WavePassThroughTestSource("failed.qb", () =>
            ++opens == 1 ? throw failure : new MemoryStream("original"u8.ToArray(), writable: false));
        var reference = new AssetReference(lifetime.Snapshot.Source.Id, "failed.qb");
        await using var reader = await ScriptContentReaderFactory.CreateAsync(source, reference, 8, lifetime);
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => reader.ReadAsync(0, 1, token)));
        Assert.Null(ScriptContentReaderFactory.GetRetirement(failure));
        await lifetime.DisposeAsync();
        Assert.Same(snapshot.Failure, await Assert.ThrowsAsync<IOException>(() => reader.ReadAsync(0, 1, token)));
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, resource.Attempts);
        Assert.Equal("original", Encoding.ASCII.GetString((await reader.ReadAsync(0, 8, token)).Bytes.Span));
        Assert.Equal(2, source.Opens);
        Assert.Equal(2, snapshot.Attempts);
        await RetireAsync(reader);
        Assert.Equal(2, order.Count);
        Assert.Equal("snapshot", order[0]);
        Assert.Equal("source", order[1]);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Source-lease cleanup failure remains retryable after the input cursor is already closed.</summary>
    [Fact]
    public async Task ReaderRetriesTheOriginalSourceLeaseWithoutReclosingItsCursor()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        await using var session = new BrowserSession();
        var order = new List<string>();
        var resource = new MeshRetirementTestOwner("source", order, failures: 1);
        await using var lifetime = await CreateLifetimeAsync(session, fixture.DirectoryPath, resource);
        var cursor = new AudioRetirementTestStream([1, 2, 3]);
        var source = new ScriptParserStreamSource(cursor);
        var reference = new AssetReference(lifetime.Snapshot.Source.Id, "original.trg");
        await using var reader = await ScriptContentReaderFactory.CreateAsync(source, reference, 3, lifetime);
        await reader.ReadAsync(0, 1, token);
        await lifetime.DisposeAsync();
        var failed = RetireAsync(reader);
        Assert.Same(resource.Failure, await Assert.ThrowsAsync<IOException>(() => failed));
        Assert.True(cursor.Closed);
        Assert.Equal(1, cursor.DisposeAttempts);
        await RetireAsync(reader);
        Assert.True(failed.IsFaulted);
        Assert.Equal(2, resource.Attempts);
        Assert.Equal(1, cursor.DisposeAttempts);
        Assert.Equal("source", Assert.Single(order));
        Assert.Equal(0, source.ReadBytesCount);
    }

    /// <summary>A source's original opening cancellation keeps failed snapshot cleanup ahead of its lease until explicit retry succeeds.</summary>
    [Fact]
    public async Task FailedOpeningCancellationRetainsSnapshotUntilReaderRetirementSucceeds()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ScriptSourceScannerFixture();
        await using var session = new BrowserSession();
        var order = new List<string>();
        var resource = new MeshRetirementTestOwner("source", order);
        var snapshot = new MeshRetirementTestOwner("snapshot", order, failures: 1);
        await using var lifetime = await CreateLifetimeAsync(session, fixture.DirectoryPath, resource);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        await cancellation.CancelAsync();
        var failure = new OperationCanceledException(cancellation.Token);
        failure.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
        using var source = new WavePassThroughTestSource("canceled.qb", () => throw failure);
        var reference = new AssetReference(lifetime.Snapshot.Source.Id, "canceled.qb");
        await using var reader = await ScriptContentReaderFactory.CreateAsync(source, reference, 1, lifetime);
        var actual = await Assert.ThrowsAsync<OperationCanceledException>(() => reader.ReadAsync(0, 1, token));
        Assert.Same(failure, actual);
        Assert.Equal(cancellation.Token, actual.CancellationToken);
        await lifetime.DisposeAsync();
        Assert.Same(snapshot.Failure, await Assert.ThrowsAsync<IOException>(() => RetireAsync(reader)));
        Assert.Equal(0, resource.Attempts);
        await RetireAsync(reader);
        Assert.Equal(2, snapshot.Attempts);
        Assert.Equal(1, resource.Attempts);
        Assert.Equal(2, order.Count);
        Assert.Equal("snapshot", order[0]);
        Assert.Equal("source", order[1]);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Creates one completed folder lifetime with optional existing prerequisites, without opening payloads.</summary>
    /// <param name="session">The caller-owned browser session retaining this generation.</param>
    /// <param name="directory">The existing bounded fixture folder.</param>
    /// <param name="resources">Prerequisites registered before the scan's normal completion boundary.</param>
    /// <returns>The caller-owned completed scan lifetime.</returns>
    private static async Task<ExploreSourceLifetime> CreateLifetimeAsync(BrowserSession session, string directory,
        params IDisposable[] resources)
    {
        await session.ReplaceAsync(new FolderAssetSource(directory), TestContext.Current.CancellationToken);
        var lifetime = new ExploreSourceLifetime(Assert.IsType<BrowserSnapshot>(session.Current));
        foreach (var resource in resources)
        {
            lifetime.RegisterResource(resource);
        }
        lifetime.CompleteScan();
        return lifetime;
    }

    /// <summary>Consumes the fresh value task from one explicit reader retirement attempt.</summary>
    /// <param name="reader">The reader retaining any unfinished input or source prerequisite.</param>
    /// <returns>The actual attempt task, preserving original failures for later assertions.</returns>
    private static Task RetireAsync(AssetContentReader reader) => reader.DisposeAsync().AsTask();
}
