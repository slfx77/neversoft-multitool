// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks exact native-capture input selection without a renderer, extraction or compatibility fallback.</summary>
public sealed class MeshRenderArchiveInputTests
{
    /// <summary>The real archive reader selects a full path and preserves local and ambiguous companion policy.</summary>
    /// <returns>Completion after the selected archive retires before fixture deletion.</returns>
    [Fact]
    public async Task OriginalArchiveSelectionKeepsDirectoryLocalCompanions()
    {
        var (path, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(
            ("other/model.ddm", [9]), ("models/model.ddm", [2, 3]),
            ("other/model.psx", [4]), ("models/model.psx", [5, 6]),
            ("first/missing.ddx", [7]), ("second/missing.ddx", [8]));
        try
        {
            await using var input = MeshRenderArchiveInput.Open(path, @"MODELS\model.ddm", ExploreStrings.Create(),
                TestContext.Current.CancellationToken);
            Assert.Equal("models/model.ddm", input.Source.Entry.FullName);
            var reference = input.GetReference(input.Source);
            Assert.Equal(new Uri(Path.GetFullPath(path)).AbsoluteUri, reference.SourceId);
            Assert.Equal("models/model.ddm", reference.Path);
            Assert.Equal("nmt-archive-entry-v1:00000001", reference.OccurrenceId);
            Assert.Equal(new byte[] { 2, 3 }, input.Source.ReadBytes());
            Assert.Equal(new byte[] { 5, 6 }, input.Source.TryReadCompanion("model.psx"));
            Assert.Null(input.Source.TryReadCompanion("missing.ddx"));
            Assert.Contains("TEST.WAD::models/model.ddm", input.Source.DisplayName, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Duplicate full paths are rejected even when their case or slash spelling differs.</summary>
    /// <param name="duplicate">The second original occurrence's path.</param>
    [Theory]
    [InlineData("models/model.ddm")]
    [InlineData("MODELS\\MODEL.DDM")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public void DuplicateOccurrencesNeverSelectTheFirst(string duplicate)
    {
        var archive = new ObservedArchive("models/model.ddm", duplicate);
        Assert.Throws<InvalidDataException>(() => MeshRenderArchiveInput.Adopt(archive, "models/model.ddm",
            ExploreStrings.Create(), TestContext.Current.CancellationToken));
        Assert.Equal(0, archive.ReadCount);
        Assert.True(archive.Disposed);
        Assert.Equal(1, archive.DisposeCount);
    }

    /// <summary>A basename does not implicitly select a member in another directory.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public void MissingFullPathDoesNotFallBackToBasename()
    {
        var archive = new ObservedArchive("models/model.ddm");
        Assert.Throws<FileNotFoundException>(() => MeshRenderArchiveInput.Adopt(archive, "model.ddm",
            ExploreStrings.Create(), TestContext.Current.CancellationToken));
        Assert.Equal(0, archive.ReadCount);
        Assert.True(archive.Disposed);
    }

    /// <summary>Invalid selectors cannot escape the source and still retire an already transferred archive.</summary>
    /// <param name="entryPath">A blank, rooted or traversing selector.</param>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/model.ddm")]
    [InlineData("C:\\model.ddm")]
    [InlineData("../model.ddm")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public void InvalidSelectorRetiresTransferredArchive(string entryPath)
    {
        var archive = new ObservedArchive("model.ddm");
        Assert.Throws<ArgumentException>(() => MeshRenderArchiveInput.Adopt(archive, entryPath,
            ExploreStrings.Create(), TestContext.Current.CancellationToken));
        Assert.Equal(0, archive.ReadCount);
        Assert.True(archive.Disposed);
    }

    /// <summary>Providing an entry does not admit a family excluded from ordinary Models browsing.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public void ExcludedArchiveFamilyRetiresWithoutReading()
    {
        var archive = new ObservedArchive("model.ddm") { Type = ArchiveAssetType.Ddx };
        Assert.Throws<NotSupportedException>(() => MeshRenderArchiveInput.Adopt(archive, "model.ddm",
            ExploreStrings.Create(), TestContext.Current.CancellationToken));
        Assert.Equal(0, archive.ReadCount);
        Assert.True(archive.Disposed);
    }

    /// <summary>Pre-cancellation wins before attempting to open even a nonexistent physical archive.</summary>
    [Fact]
    public void CanceledOpenDoesNotConsultThePhysicalSource()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var failure = Assert.Throws<OperationCanceledException>(() => MeshRenderArchiveInput.Open(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wad"), "model.ddm",
            ExploreStrings.Create(), canceled.Token));
        Assert.Equal(canceled.Token, failure.CancellationToken);
    }

    /// <summary>Cancellation after ownership transfer retains its token and the exact failed cleanup owner.</summary>
    /// <returns>Completion after explicitly retrying physical source retirement.</returns>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public async Task CanceledAdmissionPreservesCleanupRetryAndOriginalToken()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var archive = new ObservedArchive("model.ddm") { FailFirstDispose = true };
        var failure = Assert.Throws<OperationCanceledException>(() => MeshRenderArchiveInput.Adopt(archive,
            "model.ddm", ExploreStrings.Create(), canceled.Token));
        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(1, archive.DisposeCount);
        Assert.False(archive.Disposed);
        var pending = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await pending.DisposeAsync();
        Assert.Equal(2, archive.DisposeCount);
        Assert.True(archive.Disposed);
        Assert.Equal(0, archive.ReadCount);
    }

    /// <summary>Failed table enumeration preserves its original exception while cleanup remains reachable for retry.</summary>
    /// <returns>Completion after retiring the failed admission's source.</returns>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public async Task SelectionFailureKeepsTheOriginalExceptionAndOwner()
    {
        var original = new IOException("table failed");
        var archive = new ObservedArchive("model.ddm") { EntryFailure = original, FailFirstDispose = true };
        var failure = Assert.Throws<IOException>(() => MeshRenderArchiveInput.Adopt(archive, "model.ddm",
            ExploreStrings.Create(), TestContext.Current.CancellationToken));
        Assert.Same(original, failure);
        Assert.False(archive.Disposed);
        var pending = Assert.IsAssignableFrom<IAsyncDisposable>(failure.Data[StreamingMediaProcess.RetirementDataKey]);
        await pending.DisposeAsync();
        Assert.True(archive.Disposed);
        Assert.Equal(2, archive.DisposeCount);
    }

    /// <summary>An enclosing capture lease keeps the selected entry and companions readable after root release.</summary>
    /// <returns>Completion after the final capture lease physically retires the archive exactly once.</returns>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public async Task CaptureLeaseRetainsTheSameOriginalEntryUntilNativeRetirement()
    {
        var archive = new ObservedArchive("models/model.ddm", "models/model.psx");
        var input = MeshRenderArchiveInput.Adopt(archive, "models/model.ddm", ExploreStrings.Create(),
            TestContext.Current.CancellationToken);
        await using var owner = new MediaInputOwner(input);
        await using var lease = owner.AcquireLease();
        Assert.Same(archive.Table[0], input.Source.Entry);
        await owner.DisposeAsync();
        Assert.False(archive.Disposed);
        Assert.Equal(new byte[] { 11 }, input.Source.ReadBytes());
        Assert.Equal(new byte[] { 22 }, input.Source.TryReadCompanion("model.psx"));
        await lease.DisposeAsync();
        Assert.True(archive.Disposed);
        Assert.Equal(1, archive.DisposeCount);
        await owner.DisposeAsync();
        Assert.Equal(1, archive.DisposeCount);
    }

    /// <summary>Captured identities retain original ordinals and reject another source, occurrence or copied entry metadata.</summary>
    /// <returns>Completion after the exact original input retires.</returns>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes the exact fixture owner; the await-using input retires it, while the separate foreign fixture remains locally owned.")]
    public async Task CapturedReferenceKeepsOriginalOrdinalAndRejectsForeignInputs()
    {
        var archive = new ObservedArchive("other.ddm", "models/model.ddm");
        var first = archive.Table[0];
        var selected = archive.Table[1];
        await using var input = MeshRenderArchiveInput.Adopt(archive, "models/model.ddm", ExploreStrings.Create(),
            TestContext.Current.CancellationToken);
        archive.Table.Reverse();
        Assert.Same(selected, input.Source.Entry);
        var reference = input.GetReference(input.Source);
        Assert.Equal(new Uri(Path.GetFullPath(archive.ContainerPath)).AbsoluteUri, reference.SourceId);
        Assert.Equal("models/model.ddm", reference.Path);
        Assert.Equal("nmt-archive-entry-v1:00000001", reference.OccurrenceId);
        Assert.Throws<ArgumentException>(() => input.GetReference(new ArchiveAssetSource(input.Source.Backend, first)));
        Assert.Throws<ArgumentException>(() => input.GetReference(new ArchiveAssetSource(input.Source.Backend,
            new ArchiveEntry { Name = selected.Name, Size = selected.Size })));
        using var foreign = new ObservedArchive("models/model.ddm");
        var backend = ArchiveAssetBackend.TryBorrow(foreign, includeCut: false, includeZip: true);
        Assert.NotNull(backend);
        Assert.Throws<ArgumentException>(() => input.GetReference(new ArchiveAssetSource(backend, selected)));
    }

    /// <summary>Renaming the captured original object cannot silently change a retained native source identity.</summary>
    /// <returns>Completion after the mutated synthetic input retires.</returns>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public async Task CapturedReferenceRejectsChangedOriginalName()
    {
        var archive = new ObservedArchive("model.ddm");
        await using var input = MeshRenderArchiveInput.Adopt(archive, "model.ddm", ExploreStrings.Create(),
            TestContext.Current.CancellationToken);
        archive.Table[0].Name = "replacement.ddm";
        Assert.Throws<InvalidOperationException>(() => input.GetReference(input.Source));
    }

    /// <summary>Failed successful-input retirement retries its unfinished archive and never repeats completed disposal.</summary>
    /// <returns>Completion after one failed and one successful physical cleanup attempt.</returns>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000",
        Justification = "Adopt consumes this exact fixture owner; disposal counts and retained retries are asserted by the test.")]
    public async Task AdmittedOwnerRetainsItsFailedPhysicalCleanup()
    {
        var archive = new ObservedArchive("model.ddm") { FailFirstDispose = true };
        await using var input = MeshRenderArchiveInput.Adopt(archive, "model.ddm", ExploreStrings.Create(),
            TestContext.Current.CancellationToken);
        Assert.Equal("model.ddm", input.GetReference(input.Source).Path);
        await Assert.ThrowsAsync<IOException>(() => input.DisposeAsync().AsTask());
        Assert.Throws<ObjectDisposedException>(() => input.GetReference(input.Source));
        Assert.False(archive.Disposed);
        Assert.Equal(1, archive.DisposeCount);
        await input.DisposeAsync();
        Assert.True(archive.Disposed);
        Assert.Throws<ObjectDisposedException>(() => input.GetReference(input.Source));
        await input.DisposeAsync();
        Assert.Equal(2, archive.DisposeCount);
    }

    /// <summary>Observes actual transferred-source reads and disposal without native rendering or filesystem timing.</summary>
    /// <param name="paths">Exact immutable original path spellings in source order.</param>
    private sealed class ObservedArchive(params string[] paths) : IArchiveFileSystem
    {
        /// <summary>Retains the exact source entries used by selection and read assertions.</summary>
        internal List<ArchiveEntry> Table { get; } = paths.Select(path => new ArchiveEntry { Name = path, Size = 1 }).ToList();
        /// <summary>Injects a table-enumeration failure before selection can publish an input.</summary>
        internal Exception? EntryFailure { get; init; }
        /// <summary>Requests one recoverable physical cleanup failure.</summary>
        internal bool FailFirstDispose { get; init; }
        /// <summary>Counts physical cleanup attempts, including the injected failure.</summary>
        internal int DisposeCount { get; private set; }
        /// <summary>Counts entry reads so rejection can prove no payload was consumed.</summary>
        internal int ReadCount { get; private set; }
        /// <summary>Reports successful physical retirement of the original source.</summary>
        internal bool Disposed { get; private set; }
        /// <inheritdoc />
        public string DisplayPath => "original.wad";
        /// <inheritdoc />
        public string ContainerPath => "original.wad";
        /// <inheritdoc />
        public ArchiveAssetType Type { get; init; } = ArchiveAssetType.Wad;
        /// <inheritdoc />
        public int NestingDepth => 0;
        /// <inheritdoc />
        public IArchiveFileSystem? Parent => null;
        /// <inheritdoc />
        public IReadOnlyList<ArchiveEntry> Entries => EntryFailure is { } failure ? throw failure : Table;

        /// <inheritdoc />
        public byte[] ReadEntry(ArchiveEntry entry)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            var index = Table.IndexOf(entry);
            Assert.True(index >= 0);
            ReadCount++;
            return [checked((byte)((index + 1) * 11))];
        }

        /// <inheritdoc />
        public ArchiveEntry? FindByPath(string relativePath) => Table.Find(entry => entry.FullName == relativePath);
        /// <inheritdoc />
        public ArchiveEntry? FindByName(string basename) => Table.Find(entry =>
            string.Equals(entry.Name.Replace('\\', '/').Split('/')[^1], basename, StringComparison.OrdinalIgnoreCase));
        /// <inheritdoc />
        public IReadOnlyList<ArchiveEntry> FindAllByName(string basename) => Table.FindAll(entry =>
            string.Equals(entry.Name.Replace('\\', '/').Split('/')[^1], basename, StringComparison.OrdinalIgnoreCase));
        /// <inheritdoc />
        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry) => throw new NotSupportedException();

        /// <summary>Fails once when requested, keeping the original input alive for the next attempt.</summary>
        public void Dispose()
        {
            DisposeCount++;
            if (FailFirstDispose && DisposeCount == 1)
            {
                throw new IOException("archive cleanup failed");
            }
            Disposed = true;
        }
    }
}
