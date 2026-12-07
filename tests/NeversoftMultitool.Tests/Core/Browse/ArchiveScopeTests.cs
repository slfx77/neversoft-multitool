// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Browsing;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     One lifetime per entered root archive: every nestable entry is opened, breadth first, before the scan completes;
///     afterwards nothing is opened or registered on that lifetime (A2), and retirement takes every opened archive.
/// </summary>
public sealed class ArchiveScopeTests
{
    /// <summary>The opener is asked once per nestable entry, in order; the scan is complete once the scope exists.</summary>
    [Fact]
    public async Task NestedArchivesOpenBeforeTheScanCompletes()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("a.pre", [1]), ("b.txt", [2]), ("c.pre", [3]));
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        var opened = new List<string>();
        var children = new List<ArchiveRetirementTestFileSystem>();
        var lifetime = new ExploreSourceLifetime(session.Current!, static (_, _) => null, (_, entry) =>
        {
            opened.Add(entry.Name);
            var child = new ArchiveRetirementTestFileSystem();
            children.Add(child);
            return child;
        });
        var scope = await ArchiveScope.OpenSourceArchiveAsync(lifetime, null, token);
        Assert.NotNull(scope);
        await using (scope)
        {
            Assert.Equal(["a.pre", "c.pre"], opened);
            Assert.Equal(2, scope.NestedCount);
            var entries = scope.Root.Entries;
            Assert.Same(children[0], scope.NestedOf(scope.Root, entries.Single(static entry => entry.Name == "a.pre")));
            Assert.Null(scope.NestedOf(scope.Root, entries.Single(static entry => entry.Name == "b.txt")));
            using var probe = new MemoryStream();
            Assert.Throws<InvalidOperationException>(() => scope.Lifetime.RegisterResource(probe));
            Assert.Throws<InvalidOperationException>(() =>
                scope.Lifetime.OpenNested(scope.Root, entries.Single(static entry => entry.Name == "a.pre"), token));
            Assert.Equal(2, opened.Count);
        }

        Assert.All(children, static child => Assert.Equal(1, child.SuccessfulDisposals));
    }

    /// <summary>A reader's lease keeps the nested archives open after the scope is disposed, until it is released.</summary>
    [Fact]
    public async Task LastLeaseRetiresNestedArchives()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("a.pre", [1]));
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        var child = new ArchiveRetirementTestFileSystem();
        var lifetime = new ExploreSourceLifetime(session.Current!, static (_, _) => null, (_, _) => child);
        var scope = await ArchiveScope.OpenSourceArchiveAsync(lifetime, null, token);
        Assert.NotNull(scope);
        var lease = scope.AcquireLease();
        await scope.DisposeAsync();
        Assert.Equal(0, child.SuccessfulDisposals);
        await lease.DisposeAsync();
        Assert.Equal(1, child.SuccessfulDisposals);
    }

    /// <summary>A scan canceled after a nested archive opened retires that archive with the lifetime.</summary>
    [Fact]
    public async Task CanceledScanRetiresWhatItOpened()
    {
        var token = TestContext.Current.CancellationToken;
        using var fixture = new ExploreArchiveOwnershipFixture();
        var path = await fixture.WriteWadAsync(token, ("a.pre", [1]), ("c.pre", [3]));
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var children = new List<ArchiveRetirementTestFileSystem>();
        var lifetime = new ExploreSourceLifetime(session.Current!, static (_, _) => null, (_, _) =>
        {
            var child = new ArchiveRetirementTestFileSystem();
            children.Add(child);
            canceled.Cancel();
            return child;
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ArchiveScope.OpenSourceArchiveAsync(lifetime, null, canceled.Token));
        Assert.Equal(1, Assert.Single(children).SuccessfulDisposals);
        Assert.Throws<ObjectDisposedException>(() => lifetime.AcquireLease());
    }

    /// <summary>No archive to borrow, or a loose file that is no archive: nothing opens and the lifetime retires.</summary>
    [Fact]
    public async Task NoArchiveRetiresTheLifetime()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = BrowseTestFolder.Create(("notes.txt", 3));
        var snapshot = await folder.OpenFolderAsync(token);
        var borrowed = new ExploreSourceLifetime(snapshot);
        Assert.Null(await ArchiveScope.OpenSourceArchiveAsync(borrowed, null, token));
        Assert.Throws<ObjectDisposedException>(() => borrowed.AcquireLease());
        var opened = new ExploreSourceLifetime(snapshot);
        Assert.Null(await ArchiveScope.OpenFolderArchiveAsync(opened, folder.PathOf("notes.txt"), null, token));
        Assert.Throws<ObjectDisposedException>(() => opened.AcquireLease());
    }
}
