using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats;
using NeversoftMultitool.Tests.Core.Formats.ArchiveFs;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks the DS CLI's forwarding and ordered ownership through its unchanged filesystem contract.</summary>
public sealed class NdsContainerOwnershipTests
{
    private static readonly string[] RetriedOrder = ["child", "child", "root", "root"];
    private static readonly string[] PendingOrder = ["pending", "pending", "root"];
    private static readonly string[] CompletedOrder = ["child", "root"];

    /// <summary>The wrapper forwards the original occurrence/token and retries only unfinished child-before-root stages.</summary>
    [Fact]
    public void ForwardingAndOrderedDisposalRetainExactOwners()
    {
        var order = new List<string>();
        var childRelease = new AssetInputRetirementFixture("child", order, failures: 1);
        var rootRelease = new AssetInputRetirementFixture("root", order, failures: 1);
        var nested = new ArchiveEntry { Name = "main.GOB", Size = 1 };
        var member = new ArchiveEntry { Name = "asset.bin", Size = 3 };
        using var input = new MemoryStream([7, 11, 19], writable: false);
        var child = new ObservedArchive(ArchiveAssetType.Gob, [member], childRelease) { Input = input };
        var root = new ObservedArchive(ArchiveAssetType.Nds, [nested], rootRelease)
        {
            OpenNested = (entry, admissionToken) =>
            {
                Assert.Same(nested, entry);
                Assert.Equal(CancellationToken.None, admissionToken);
                return child;
            }
        };
        var wrapper = NdsContainer.Open("original.nds", path =>
        {
            Assert.Equal("original.nds", path);
            return root;
        });
        Assert.NotNull(wrapper);
        Assert.Same(child.Entries, wrapper.Entries);
        Assert.Same(member, wrapper.FindByPath(member.FullName));
        Assert.Same(member, wrapper.FindByName(member.Name));
        Assert.Same(member, Assert.Single(wrapper.FindAllByName(member.Name)));
        var token = TestContext.Current.CancellationToken;
        Assert.Same(input, wrapper.OpenRead(member, token));
        Assert.Same(member, child.LastOpenedEntry);
        Assert.Equal(token, child.LastOpenToken);
        Assert.Equal(7, input.ReadByte());
        Assert.Null(wrapper.TryOpenNested(member, token));
        Assert.Equal(token, child.LastNestedToken);

        var first = Assert.Throws<IOException>(wrapper.Dispose);
        Assert.Same(childRelease.Failure, first);
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(first.Data[StreamingMediaProcess.RetirementDataKey]);
        Assert.Equal(0, rootRelease.Attempts);
        var second = Assert.Throws<IOException>(wrapper.Dispose);
        Assert.Same(rootRelease.Failure, second);
        Assert.Same(owner, second.Data[StreamingMediaProcess.RetirementDataKey]);
        wrapper.Dispose();
        wrapper.Dispose();
        Assert.Equal(RetriedOrder, order);
        Assert.Equal(1, childRelease.SuccessfulDisposals);
        Assert.Equal(1, rootRelease.SuccessfulDisposals);
    }

    /// <summary>Failed nested admission preserves the original error and any pending input ahead of the owned root.</summary>
    /// <param name="marked">Whether admission already retained an unfinished input.</param>
    /// <returns>Explicit retirement of the pending prerequisite and root.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedAdmissionRetainsPrerequisiteBeforeRoot(bool marked)
    {
        var order = new List<string>();
        var rootRelease = new AssetInputRetirementFixture("root", order);
        var pending = new AssetInputRetirementFixture("pending", order, failures: 1);
        var failure = new InvalidDataException("Original nested admission failed.");
        if (marked)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = pending;
        }
        var root = new ObservedArchive(ArchiveAssetType.Nds, [new ArchiveEntry { Name = "main.gob" }], rootRelease)
        {
            OpenNested = (_, _) => throw failure
        };

        Assert.Same(failure, Assert.Throws<InvalidDataException>(() => NdsContainer.Open("cart.nds", _ => root)));

        if (marked)
        {
            Assert.Equal(0, pending.Attempts);
            Assert.Equal(0, rootRelease.Attempts);
            var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
            try
            {
                var cleanup = await Assert.ThrowsAsync<IOException>(() => RetireAsync(owner));
                Assert.Same(pending.Failure, cleanup);
                Assert.Equal(0, rootRelease.Attempts);
            }
            finally { await owner.DisposeAsync(); }
            Assert.Equal(PendingOrder, order);
        }
        else
        {
            Assert.Equal(0, pending.Attempts);
            Assert.False(failure.Data.Contains(StreamingMediaProcess.RetirementDataKey));
        }
        Assert.Equal(1, rootRelease.SuccessfulDisposals);
    }

    /// <summary>A declined root whose cleanup fails exposes that same owner for retry instead of losing it with null admission.</summary>
    /// <returns>Explicit retirement of the root after its failed initial close.</returns>
    [Fact]
    public async Task DeclinedRootRetirementFailureRemainsRetryable()
    {
        var order = new List<string>();
        var release = new AssetInputRetirementFixture("root", order, failures: 1);
        var root = new ObservedArchive(ArchiveAssetType.Nds, [], release);

        var failure = Assert.Throws<IOException>(() => NdsContainer.Open("cart.nds", _ => root));

        Assert.Same(release.Failure, failure);
        Assert.Equal(1, release.Attempts);
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await owner.DisposeAsync();
        await owner.DisposeAsync();
        Assert.Equal(2, release.Attempts);
        Assert.Equal(1, release.SuccessfulDisposals);
    }

    /// <summary>The wrapper's synchronous ordered retirement works on a context that cannot pump continuations.</summary>
    /// <returns>A bounded wait for the context-isolated worker.</returns>
    [Fact]
    public async Task WrapperRetirementDoesNotRequireContextPumping()
    {
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            var context = new NestedGobCapturedInputFixture.NonPumpingContext();
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var order = new List<string>();
                var child = new ObservedArchive(ArchiveAssetType.Gob, [], new AssetInputRetirementFixture("child", order));
                var root = new ObservedArchive(ArchiveAssetType.Nds, [new ArchiveEntry { Name = "main.gob" }],
                    new AssetInputRetirementFixture("root", order)) { OpenNested = (_, _) => child };
                using (var wrapper = NdsContainer.Open("cart.nds", _ => root))
                {
                    Assert.NotNull(wrapper);
                }
                Assert.Equal(CompletedOrder, order);
                completion.SetResult(context.Posts);
            }
            catch (Exception error) { completion.SetException(error); }
            finally { SynchronizationContext.SetSynchronizationContext(null); }
        }) { IsBackground = true };
        worker.UnsafeStart();
        Assert.Equal(0, await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    /// <summary>Awaits one fresh retry without consuming a disposal ValueTask more than once.</summary>
    /// <param name="owner">The exact retained owner whose pending stage is retried.</param>
    /// <returns>Completion of this disposal attempt.</returns>
    private static async Task RetireAsync(IAsyncDisposable owner) => await owner.DisposeAsync();

    /// <summary>Exposes original filesystem operations and independently retryable close stages without payload I/O.</summary>
    /// <param name="type">The admitted root/child type.</param><param name="entries">Original occurrence list.</param>
    /// <param name="retirement">The exact observed release stage.</param>
    private sealed class ObservedArchive(ArchiveAssetType type, IReadOnlyList<ArchiveEntry> entries,
        AssetInputRetirementFixture retirement) : IArchiveFileSystem
    {
        public string DisplayPath => "original.nds";
        public string ContainerPath => "original.nds";
        public ArchiveAssetType Type => type;
        public int NestingDepth => type == ArchiveAssetType.Gob ? 1 : 0;
        public IArchiveFileSystem? Parent => null;
        public IReadOnlyList<ArchiveEntry> Entries => entries;
        internal Func<ArchiveEntry, CancellationToken, IArchiveFileSystem?>? OpenNested { get; init; }
        internal Stream? Input { get; init; }
        internal ArchiveEntry? LastOpenedEntry { get; private set; }
        internal CancellationToken LastOpenToken { get; private set; }
        internal CancellationToken LastNestedToken { get; private set; }

        /// <inheritdoc />
        public byte[] ReadEntry(ArchiveEntry entry) => throw new InvalidOperationException("Forwarding materialized an entry.");

        /// <inheritdoc />
        public Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastOpenedEntry = entry;
            LastOpenToken = cancellationToken;
            return Input ?? throw new InvalidOperationException("Unexpected entry stream.");
        }

        /// <inheritdoc />
        public ArchiveEntry? FindByPath(string relativePath) => entries.FirstOrDefault(entry => entry.FullName == relativePath);

        /// <inheritdoc />
        public ArchiveEntry? FindByName(string basename) => entries.FirstOrDefault(entry => entry.Name == basename);

        /// <inheritdoc />
        public IReadOnlyList<ArchiveEntry> FindAllByName(string basename) => entries.Where(entry => entry.Name == basename).ToArray();

        /// <inheritdoc />
        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry) => TryOpenNested(entry, CancellationToken.None);

        /// <inheritdoc />
        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastNestedToken = cancellationToken;
            return OpenNested?.Invoke(entry, cancellationToken);
        }

        /// <inheritdoc />
        public void Dispose() => retirement.Dispose();
    }
}
