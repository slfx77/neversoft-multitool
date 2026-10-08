using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Exercises original archive occurrences through real WAD parsing, shared references and source leases.</summary>
public sealed class ExploreArchiveOccurrenceTests
{
    /// <summary>Preserves duplicate normalized paths, original ordinals and independent payloads through filtered enumeration and reopening.</summary>
    [Fact]
    public async Task DuplicatePathsKeepOriginalOrdinalsAcrossFilteringAndReopening()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("other/lead.txt", [9]),
            ("movies/shared.sfd", [11, 12, 13]), ("MOVIES\\SHARED.SFD", [21, 22, 23]),
            ("movies/shared.sfd", [31, 32, 33]));
        await using var source = new ExploreArchiveSource(path);
        var all = await EnumerateReferencesAsync(source, null, token);
        var filtered = await EnumerateReferencesAsync(source, "movies", token);
        Assert.Equal(4, all.Count);
        Assert.Equal(new[] { all[1], all[2], all[3] }, filtered);
        Assert.Equal("movies/shared.sfd", all[1].Path);
        Assert.Equal("MOVIES/SHARED.SFD", all[2].Path);
        Assert.Equal(all[1].Path, all[3].Path);
        Assert.Equal("nmt-archive-entry-v1:00000001", all[1].OccurrenceId);
        Assert.Equal("nmt-archive-entry-v1:00000002", all[2].OccurrenceId);
        Assert.Equal("nmt-archive-entry-v1:00000003", all[3].OccurrenceId);
        var backend = source.BorrowLegacyBackend();
        Assert.NotNull(backend);
        Assert.NotSame(backend.Entries[1], backend.Entries[3]);
        Assert.Equal(all[3], source.GetReference(new ArchiveAssetSource(backend, backend.Entries[3])));
        Assert.Equal(new byte[] { 11, 12, 13 }, await ReadBytesAsync(source, all[1], token));
        Assert.Equal(new byte[] { 21, 22, 23 }, await ReadBytesAsync(source, all[2], token));
        Assert.Equal(new byte[] { 31, 32, 33 }, await ReadBytesAsync(source, all[3], token));
        var caseAlias = new AssetReference(source.Id, "movies/shared.sfd", all[2].OccurrenceId);
        Assert.Equal(new byte[] { 21, 22, 23 }, await ReadBytesAsync(source, caseAlias, token));
        var legacy = new AssetReference(source.Id, "MOVIES\\SHARED.SFD");
        Assert.Equal(new byte[] { 11, 12, 13 }, await ReadBytesAsync(source, legacy, token));
        Assert.Equal(all, await EnumerateReferencesAsync(source, null, token));
        await using var reopened = new ExploreArchiveSource(path);
        Assert.Equal(all, await EnumerateReferencesAsync(reopened, null, token));
    }

    /// <summary>Requires actual filesystem and original entry reference ownership while admitting another adapter over that same filesystem.</summary>
    [Fact]
    public async Task ReferenceCreationRequiresTheOwnedFilesystemAndEntryObject()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("movie.sfd", [41, 42, 43]));
        await using var source = new ExploreArchiveSource(path);
        await using var other = new ExploreArchiveSource(path);
        var backend = source.BorrowLegacyBackend();
        var foreignBackend = other.BorrowLegacyBackend();
        Assert.NotNull(backend);
        Assert.NotNull(foreignBackend);
        var original = Assert.Single(backend.Entries);
        var copy = new ArchiveEntry
        {
            Name = original.Name, Directory = original.Directory, Size = original.Size,
            Offset = original.Offset, IsCompressed = original.IsCompressed,
            CompressedSize = original.CompressedSize, InCompanion = original.InCompanion, Crc = original.Crc
        };
        Assert.Throws<ArgumentException>(() => source.GetReference(new ArchiveAssetSource(backend, copy)));
        Assert.Throws<ArgumentException>(() => source.GetReference(new ArchiveAssetSource(foreignBackend, original)));
        var borrowed = ArchiveAssetBackend.TryBorrowLegacy(backend.FileSystem);
        Assert.NotNull(borrowed);
        Assert.Equal(source.GetReference(new ArchiveAssetSource(backend, original)),
            source.GetReference(new ArchiveAssetSource(borrowed, original)));
    }

    /// <summary>Rejects unsupported token spellings and unknown ordinals even when the legacy logical path exists.</summary>
    /// <param name="occurrence">The malformed, noncanonical or absent occurrence token.</param>
    [Theory]
    [InlineData("entry:00000000")]
    [InlineData("NMT-ARCHIVE-ENTRY-V1:00000000")]
    [InlineData("nmt-archive-entry-v1:0")]
    [InlineData("nmt-archive-entry-v1:00000001")]
    [InlineData("nmt-archive-entry-v1:80000000")]
    [InlineData("nmt-archive-entry-v1:0000000g")]
    public async Task InvalidOccurrencesNeverFallBackToExistingPaths(string occurrence)
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("movie.sfd", [51, 52, 53]));
        await using var source = new ExploreArchiveSource(path);
        var reference = new AssetReference(source.Id, "movie.sfd", occurrence);
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await source.OpenReadAsync(reference, token));
        Assert.Equal(new byte[] { 51, 52, 53 },
            await ReadBytesAsync(source, new AssetReference(source.Id, "movie.sfd"), token));
    }

    /// <summary>Refuses a valid ordinal paired with another existing path or a foreign source identity.</summary>
    [Fact]
    public async Task QualifiedReadsValidateBothLogicalPathAndSourceIdentity()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("first.sfd", [61]), ("second.sfd", [62]));
        await using var source = new ExploreArchiveSource(path);
        var entries = await EnumerateReferencesAsync(source, null, token);
        var wrongPath = new AssetReference(source.Id, entries[1].Path, entries[0].OccurrenceId);
        var wrongSource = new AssetReference("another-source", entries[0].Path, entries[0].OccurrenceId);
        await Assert.ThrowsAsync<ArgumentException>(async () => await source.OpenReadAsync(wrongPath, token));
        await Assert.ThrowsAsync<ArgumentException>(async () => await source.OpenReadAsync(wrongSource, token));
        Assert.Equal(new byte[] { 62 }, await ReadBytesAsync(source, entries[1], token));
    }

    /// <summary>Fails closed when an exposed original entry is renamed after its source table was captured.</summary>
    [Fact]
    public async Task CapturedOccurrenceRejectsEntryNameMutation()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("movie.sfd", [71]));
        await using var source = new ExploreArchiveSource(path);
        var backend = source.BorrowLegacyBackend();
        Assert.NotNull(backend);
        var original = Assert.Single(backend.Entries);
        var adapter = new ArchiveAssetSource(backend, original);
        var reference = source.GetReference(adapter);
        original.Name = "renamed.sfd";
        Assert.True(source.Owns(adapter));
        Assert.Throws<InvalidOperationException>(() => source.GetReference(adapter));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await source.OpenReadAsync(reference, token));
    }

    /// <summary>Preserves exact caller cancellation without disposing the archive or changing the qualified occurrence.</summary>
    [Fact]
    public async Task QualifiedReadPreservesCancellationTokenAndOwner()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("movie.sfd", [81]));
        await using var source = new ExploreArchiveSource(path);
        var reference = Assert.Single(await EnumerateReferencesAsync(source, null, token));
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        await canceled.CancelAsync();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await source.OpenReadAsync(reference, canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.Equal(new byte[] { 81 }, await ReadBytesAsync(source, reference, token));
    }

    /// <summary>Keeps an original duplicate occurrence readable through its retained lease after replacement, then rejects access after retirement.</summary>
    [Fact]
    public async Task QualifiedOccurrenceRetainsItsOriginalSourceLease()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("movie.sfd", [91]), ("movie.sfd", [92]));
        await using var source = new ExploreArchiveSource(path);
        await using var session = new BrowserSession();
        await session.ReplaceAsync(source, token);
        await using var lease = session.AcquireCurrent();
        Assert.NotNull(lease);
        var references = await EnumerateReferencesAsync(source, null, token);
        await session.ReplaceAsync(new FolderAssetSource(fixture.DirectoryPath), token);
        Assert.True(lease.Snapshot.CancellationToken.IsCancellationRequested);
        Assert.Equal(new byte[] { 92 }, await ReadBytesAsync(source, references[1], token));
        await lease.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await source.OpenReadAsync(references[1], token));
    }

    /// <summary>Keeps raw-ROM references path-only and rejects fabricated archive occurrence selectors.</summary>
    [Fact]
    public async Task RawRomRejectsArchiveOccurrences()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = Path.Combine(fixture.DirectoryPath, "fixture.rom");
        await File.WriteAllBytesAsync(path, new byte[] { 101, 102 }, token);
        await using var source = new ExploreArchiveSource(path);
        var reference = Assert.Single(await EnumerateReferencesAsync(source, null, token));
        Assert.Null(reference.OccurrenceId);
        Assert.Equal(new byte[] { 101, 102 }, await ReadBytesAsync(source, reference, token));
        var qualified = new AssetReference(source.Id, reference.Path, "nmt-archive-entry-v1:00000000");
        await Assert.ThrowsAsync<ArgumentException>(async () => await source.OpenReadAsync(qualified, token));
    }

    /// <summary>Collects the real source's small fixture references without recreating its selection or identity logic.</summary>
    /// <param name="source">The retained actual archive source.</param>
    /// <param name="prefix">The original source filter, or null for the complete table.</param>
    /// <param name="cancellationToken">The test token used by the source enumerator.</param>
    /// <returns>References in actual source enumeration order.</returns>
    private static async Task<List<AssetReference>> EnumerateReferencesAsync(ExploreArchiveSource source,
        string? prefix, CancellationToken cancellationToken)
    {
        var references = new List<AssetReference>();
        await foreach (var entry in source.EnumerateAsync(prefix, cancellationToken))
        {
            references.Add(entry.Reference);
        }
        return references;
    }

    /// <summary>Reads a tiny expected payload through the actual source stream while keeping ownership with its caller.</summary>
    /// <param name="source">The leased source owning the archive handle.</param>
    /// <param name="reference">The real qualified or legacy reference under test.</param>
    /// <param name="cancellationToken">The token propagated to opening and copying.</param>
    /// <returns>The small synthetic payload for an independent byte oracle.</returns>
    private static async Task<byte[]> ReadBytesAsync(ExploreArchiveSource source, AssetReference reference,
        CancellationToken cancellationToken)
    {
        await using var stream = await source.OpenReadAsync(reference, cancellationToken);
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes, cancellationToken);
        return bytes.ToArray();
    }
}
