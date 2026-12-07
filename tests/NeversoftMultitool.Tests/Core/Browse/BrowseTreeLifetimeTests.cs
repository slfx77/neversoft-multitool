// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>
///     Who owns an archive scope when opens overlap: a superseded open retires the scope it made, an open still
///     running when the tree closes retires its new scope, and closing the tree retires every scope it kept.
/// </summary>
/// <remarks>
///     The open is held where the scope reports the first nested archive (game.jar inside TEST.WAD): a progress
///     that is not <see cref="Progress{T}" /> is called on the opening worker, after the root WAD opened and before
///     the scope is handed to the tree.
/// </remarks>
public sealed class BrowseTreeLifetimeTests
{
    private static readonly byte[] Text = [9, 8];

    /// <summary>The newer open wins; the older one's scope is retired, and the tree keeps the newer one only.</summary>
    [Fact]
    public async Task SupersededEnterRetiresItsScope()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = JarWadFolder("Archives/TEST");
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/TEST.WAD")!;
        var held = new HeldProgress();
        Task first;
        try
        {
            first = tree.EnterArchiveAsync(wad, held, token);
            await held.Reached.WaitAsync(token);
            await tree.EnterArchiveAsync(wad, null, token);
            Assert.True(BrowseNavigation.CanShow(wad));
        }
        finally
        {
            held.Release();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(1, tree.ScopeCount);
        var scope = Assert.IsType<ArchiveEntryOrigin>(tree.Find("Archives/TEST.WAD/game.jar")!.Origin).Scope;
        Assert.True(tree.Holds(scope));
        Assert.True(BrowseNavigation.CanShow(wad));
    }

    /// <summary>Closing the tree during an open cancels it; the scope it opened is not kept, and the node can open later.</summary>
    [Fact]
    public async Task DisposeDuringEnterRetiresTheNewScope()
    {
        var token = TestContext.Current.CancellationToken;
        await using var folder = JarWadFolder("Archives/TEST");
        // Disposed by the test; the second disposal returns the same task.
        await using var tree = await folder.LoadFolderTreeAsync(token);
        var wad = tree.Find("Archives/TEST.WAD")!;
        var held = new HeldProgress();
        Task first;
        Task disposal;
        try
        {
            first = tree.EnterArchiveAsync(wad, held, token);
            await held.Reached.WaitAsync(token);
            disposal = tree.DisposeAsync().AsTask();
        }
        finally
        {
            held.Release();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await disposal.WaitAsync(token);
        Assert.Equal(BrowseChildState.NotLoaded, wad.ChildState);
        Assert.Equal(0, tree.ScopeCount);
    }

    /// <summary>Closing the tree retires every scope it kept, and none can be leased afterwards.</summary>
    [Fact]
    public async Task DisposeRetiresEveryScope()
    {
        var token = TestContext.Current.CancellationToken;
        var (wad, hed) = BrowseTestArchives.Wad(("one.txt", Text));
        var (other, otherHed) = BrowseTestArchives.Wad(("two.txt", Text));
        await using var folder = BrowseTestFolder.CreateFiles(("Archives/TEST.WAD", wad), ("Archives/TEST.HED", hed),
            ("Other/TWO.WAD", other), ("Other/TWO.HED", otherHed));
        // Disposed by the test; the second disposal returns the same task.
        await using var tree = await folder.LoadFolderTreeAsync(token);
        await tree.EnterArchiveAsync(tree.Find("Archives/TEST.WAD")!, null, token);
        await tree.EnterArchiveAsync(tree.Find("Other/TWO.WAD")!, null, token);
        var scopes = new[] { "Archives/TEST.WAD/one.txt", "Other/TWO.WAD/two.txt" }
            .Select(path => Assert.IsType<ArchiveEntryOrigin>(tree.Find(path)!.Origin).Scope)
            .ToArray();
        Assert.Equal(2, tree.ScopeCount);
        Assert.NotSame(scopes[0], scopes[1]);

        await tree.DisposeAsync();

        Assert.Equal(0, tree.ScopeCount);
        foreach (var scope in scopes)
        {
            Assert.False(tree.Holds(scope));
            Assert.Throws<ObjectDisposedException>(() => scope.AcquireLease());
        }
    }

    /// <summary>A folder holding a WAD (with its HED) whose one entry is a JAR, so opening it reports game.jar.</summary>
    /// <param name="stem">The WAD's path without extension.</param>
    /// <returns>The owned folder.</returns>
    private static BrowseTestFolder JarWadFolder(string stem)
    {
        var (wad, hed) = BrowseTestArchives.Wad(("game.jar", BrowseTestArchives.Jar(("res/a.txt", Text))));
        return BrowseTestFolder.CreateFiles((stem + ".WAD", wad), (stem + ".HED", hed));
    }

    /// <summary>Holds the opening worker at its first report until the test releases it.</summary>
    private sealed class HeldProgress : IProgress<string>
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes when the worker reports and waits.</summary>
        internal Task Reached => _reached.Task;

        /// <summary>Lets the worker go on; later reports pass at once.</summary>
        internal void Release() => _released.TrySetResult();

        /// <inheritdoc />
        public void Report(string value)
        {
            _reached.TrySetResult();
            if (!_released.Task.Wait(TimeSpan.FromMinutes(1)))
            {
                throw new TimeoutException("The held open was never released.");
            }
        }
    }
}
