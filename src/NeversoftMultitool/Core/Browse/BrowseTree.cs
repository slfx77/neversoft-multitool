// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The Files tree of one opened source in its original structure: the folder's files under their folders, or the
///     entries of an archive or single file opened as the source. Archives are entered in place: opening one lists its
///     entries under its own folders, with the archives nested in it as rows that open the same way. Only names are
///     classified while listing.
/// </summary>
/// <remarks>
///     Listed once per source generation on a worker and read on the UI thread. Each entered root archive gets one
///     <see cref="ArchiveScope" />, one lifetime that opens every archive nested in it before its scan completes; an
///     archive nested in an entered one only lists what its scope opened, so nothing is opened or registered on a
///     completed lifetime. The tree owns the scopes; <see cref="DisposeAsync" /> retires them after any open in
///     progress settles. Call <see cref="EnterArchiveAsync" /> on the context that reads the tree: it adopts the new
///     children there. Container files (a PSX's textures) are listed by <see cref="Members" />, which the tree
///     disposes first.
/// </remarks>
internal sealed class BrowseTree : IAsyncDisposable
{
    /// <summary>The reason an archive name that does not open gives.</summary>
    internal static readonly DocumentText NotAnArchive = DocumentText.Resource("Files.Reason.NotArchive");

    /// <summary>The reason a disc image gives: Archive Extractor reads it, Files does not list it yet.</summary>
    internal static readonly DocumentText DiscImageNotListed = DocumentText.Resource("Files.Reason.DiscImage");

    private readonly Dictionary<BrowseNode, object> _attempts = new(ReferenceEqualityComparer.Instance);
    private readonly BrowseClassifier _classifier;
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, BrowseNode> _index;
    private readonly HashSet<Task> _opening = [];
    private readonly List<ArchiveScope> _scopes = [];
    private Task? _disposal;
    private bool _disposed;

    /// <summary>Adopts a listed source.</summary>
    /// <param name="snapshot">The source generation it was listed from.</param>
    /// <param name="classifier">The name classifier, also used for entries of archives entered later.</param>
    /// <param name="listed">The root with its children, the paths, the count and any scope, which the tree now owns.</param>
    private BrowseTree(BrowserSnapshot snapshot, BrowseClassifier classifier, BrowseSourceListing.Listed listed)
    {
        Snapshot = snapshot;
        _classifier = classifier;
        Root = listed.Root;
        FileCount = listed.FileCount;
        Members = new BrowseMemberLevels(this);
        _index = new Dictionary<string, BrowseNode>(snapshot.Source.PathComparer);
        AddPaths(listed.Paths);
        if (listed.Scope is not null)
        {
            _scopes.Add(listed.Scope);
        }
    }

    /// <summary>The source generation the tree was listed from.</summary>
    public BrowserSnapshot Snapshot { get; }

    /// <summary>The root: the opened folder, or the archive or file opened as the source.</summary>
    public BrowseNode Root { get; }

    /// <summary>The container files of this tree: lists a claimed file's members and owns what that opened.</summary>
    public BrowseMemberLevels Members { get; }

    /// <summary>
    ///     How many entries the source listed: the folder's files, or the entries of the archive opened as the source;
    ///     entries of archives entered later are not counted.
    /// </summary>
    public int FileCount { get; }

    /// <summary>How many archive scopes the tree owns now; tests read it to see that superseded opens retire theirs.</summary>
    internal int ScopeCount
    {
        get
        {
            lock (_gate)
            {
                return _scopes.Count;
            }
        }
    }

    /// <summary>Lists a folder source: every file under its folders; the root is a folder named after the folder.</summary>
    /// <param name="snapshot">The window's current folder source generation.</param>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="cancellationToken">Stops the listing; the source's own retirement stops it as well.</param>
    /// <returns>The tree, built off the calling thread.</returns>
    /// <exception cref="ArgumentNullException">The snapshot or classifier is null.</exception>
    /// <exception cref="InvalidOperationException">The snapshot was already replaced.</exception>
    /// <exception cref="OperationCanceledException">The listing was canceled or the source retired.</exception>
    /// <exception cref="IOException">The folder cannot be listed, for example an unreadable subfolder.</exception>
    public static async Task<BrowseTree> LoadFolderAsync(BrowserSnapshot snapshot, BrowseClassifier classifier,
        CancellationToken cancellationToken)
    {
        var listed = await BrowseSourceListing.ListFolderAsync(snapshot, classifier, cancellationToken)
            .ConfigureAwait(false);
        return new BrowseTree(snapshot, classifier, listed);
    }

    /// <summary>
    ///     Lists an archive opened as the source, entered at once: its own scope opens the archive's nested archives,
    ///     and its entries are listed under the folders their paths name. A plain file opened as the source (no archive
    ///     to enter) lists itself as the one entry.
    /// </summary>
    /// <param name="snapshot">The window's current archive source generation.</param>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="cancellationToken">Stops the listing; the source's own retirement stops it as well.</param>
    /// <returns>The tree, built off the calling thread; it owns the archive's scope.</returns>
    /// <exception cref="ArgumentNullException">The snapshot or classifier is null.</exception>
    /// <exception cref="InvalidOperationException">The snapshot was already replaced.</exception>
    /// <exception cref="OperationCanceledException">The listing was canceled or the source retired.</exception>
    public static async Task<BrowseTree> LoadArchiveAsync(BrowserSnapshot snapshot, BrowseClassifier classifier,
        CancellationToken cancellationToken)
    {
        var listed = await BrowseSourceListing.ListArchiveAsync(snapshot, classifier, cancellationToken)
            .ConfigureAwait(false);
        return new BrowseTree(snapshot, classifier, listed);
    }

    /// <summary>Finds a node by its path from the source root; the first one when several entries share the path.</summary>
    /// <param name="path">
    ///     A '/'- or '\'-separated path; empty for the root. Entries of an entered archive and members of a listed
    ///     container count.
    /// </param>
    /// <returns>The node, or null when no listed or entered level has such a path.</returns>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    public BrowseNode? Find(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var normalized = path.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0)
        {
            return Root;
        }

        BrowseNode? found;
        lock (_gate)
        {
            found = _index.GetValueOrDefault(normalized);
        }

        return found ?? Members.Find(normalized);
    }

    /// <summary>Gets the exact loose level selected in this still-current tree.</summary>
    internal AssetReference? LevelReference(BrowseNode? node) =>
        !Snapshot.CancellationToken.IsCancellationRequested &&
        node is { LevelName: not null, Origin: SourceEntryOrigin entry } && ReferenceEquals(Find(node.Path), node)
            ? entry.Reference : null;

    /// <summary>
    ///     Opens an archive node and adopts its entries as its children, or records why it did not open. A root archive
    ///     under the folder opens in a new scope with every archive nested in it; an archive nested in an entered one
    ///     lists what its scope already opened.
    /// </summary>
    /// <param name="archive">A node <see cref="BrowseNavigation.OpensAsArchive" /> accepts: an archive, or a loose file with an archive name.</param>
    /// <param name="progress">Receives the nested archive being opened, for an "Opening" status; or null.</param>
    /// <param name="cancellationToken">Stops opening; the tree's disposal and the source's retirement stop it too.</param>
    /// <returns>Completion once the node is Loaded or Failed; a loaded or failed node returns at once.</returns>
    /// <remarks>
    ///     A file with an archive name that opens becomes an Archive. An archive name that does not open becomes a
    ///     File, Failed with <see cref="NotAnArchive" />; a disc image keeps its kind, Failed with
    ///     <see cref="DiscImageNotListed" />; an error while opening leaves the kind and records the error's text.
    ///     Failures are recorded on the node, not thrown. Only the newest open of a node changes it.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    /// <exception cref="ArgumentException">The node cannot be opened or belongs to another tree.</exception>
    /// <exception cref="ObjectDisposedException">The tree was disposed.</exception>
    /// <exception cref="OperationCanceledException">
    ///     Opening was canceled or superseded by a newer open, or the tree or source closed; the node can be opened again.
    /// </exception>
    public async Task EnterArchiveAsync(BrowseNode archive, IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (BrowseNavigation.CanShow(archive) || archive.ChildState == BrowseChildState.Failed)
        {
            return;
        }

        if (!BrowseNavigation.OpensAsArchive(archive) || !Owns(archive))
        {
            throw new ArgumentException("Only an archive node of this tree can be opened.", nameof(archive));
        }

        var attempt = new object();
        CancellationTokenSource linked;
        Task<BrowseOpenedLevel?> work;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token,
                Snapshot.CancellationToken);
            var token = linked.Token;
            work = Task.Run(() => OpenLevelAsync(archive, progress, token), token);
            _opening.Add(work);
            _attempts[archive] = attempt;
        }

        archive.SetPending(BrowseChildState.Loading);
        BrowseOpenedLevel? opened = null;
        Exception? failure = null;
        try
        {
            // Resume where the tree is read: the node changes there.
            opened = await work.ConfigureAwait(true);
        }
        catch (Exception error)
        {
            failure = error;
        }

        var canceled = linked.IsCancellationRequested || failure is OperationCanceledException;
        linked.Dispose();
        if (!await SettleAsync(archive, attempt, work, opened, canceled).ConfigureAwait(true))
        {
            throw new OperationCanceledException(cancellationToken.IsCancellationRequested
                ? cancellationToken
                : CancellationToken.None);
        }

        if (failure is not null)
        {
            archive.SetPending(BrowseChildState.Failed, DocumentText.Raw(failure.Message));
        }
        else if (opened?.Declined is { } reason)
        {
            archive.SetPending(BrowseChildState.Failed, reason);
        }
        else if (opened is null)
        {
            if (archive.Kind == BrowseNodeKind.Archive)
            {
                archive.Kind = BrowseNodeKind.File;
            }

            archive.SetPending(BrowseChildState.Failed, NotAnArchive);
        }
        else
        {
            archive.Kind = BrowseNodeKind.Archive;
            // Sorted on the worker; only adopted here.
            archive.AdoptOrderedChildren(opened.Children);
        }
    }

    /// <summary>Whether the tree still owns a scope, so its entries may be read; false once the tree is disposed.</summary>
    /// <param name="scope">The scope of an entry's origin.</param>
    /// <returns>True while the tree owns the scope.</returns>
    /// <exception cref="ArgumentNullException">The scope is null.</exception>
    public bool Holds(ArchiveScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (_gate)
        {
            return !_disposed && _scopes.Contains(scope);
        }
    }

    /// <summary>Waits for opens in progress, then retires every scope the tree owns, newest first.</summary>
    /// <returns>The same task on every call.</returns>
    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    /// <summary>
    ///     Runs on a worker: finds the archive a node shows, opening a new scope for a root archive, and lists it in
    ///     display order. A disc image is declined with its reason before anything is opened.
    /// </summary>
    /// <param name="node">The node being opened.</param>
    /// <param name="progress">Receives the nested archive being opened.</param>
    /// <param name="token">Stops opening.</param>
    /// <returns>The listed level, a declined one with its reason, or null when the node is no archive this tree opens.</returns>
    private async Task<BrowseOpenedLevel?> OpenLevelAsync(BrowseNode node, IProgress<string>? progress,
        CancellationToken token)
    {
        ArchiveScope? created = null;
        ArchiveScope scope;
        IArchiveFileSystem archive;
        string? discPath = null;
        switch (node.Origin)
        {
            case ArchiveEntryOrigin entry when entry.Scope.NestedOf(entry.FileSystem, entry.Entry) is { } nested:
                scope = entry.Scope;
                archive = nested;
                break;
            case SourceEntryOrigin loose when BrowseSourceFiles.PhysicalPath(Snapshot.Source, loose) is { } fullPath:
                if (BrowseSourceFiles.IsDiscImage(fullPath))
                {
                    return BrowseOpenedLevel.NotListed(DiscImageNotListed);
                }

                created = Snapshot.Source is FolderAssetSource
                    ? await OpenRootAsync(fullPath, progress, token).ConfigureAwait(false)
                    : null;
                if (created is null)
                {
                    return null;
                }

                scope = created;
                archive = created.Root;
                discPath = fullPath;
                break;
            default:
                return null;
        }

        try
        {
            var builder = scope.ListLevel(node, archive, _classifier, token);
            var children = builder.Complete(token);
            if (discPath is not null)
            {
                BrowseLevelNames.NameDiscArchive(discPath, children, token);
            }

            return new BrowseOpenedLevel(created, children, builder.Paths);
        }
        catch
        {
            if (created is not null)
            {
                await ReleaseAsync(created).ConfigureAwait(false);
            }

            throw;
        }
    }

    /// <summary>Opens a physical archive of the folder in a new scope, which the tree keeps.</summary>
    /// <param name="fullPath">The archive file's full path.</param>
    /// <param name="progress">Receives the nested archive being opened.</param>
    /// <param name="token">Stops opening.</param>
    /// <returns>The scope the tree now owns, or null when the file is not an archive the tree can open.</returns>
    private async Task<ArchiveScope?> OpenRootAsync(string fullPath, IProgress<string>? progress,
        CancellationToken token)
    {
#pragma warning disable CA2000 // The scope takes the lifetime and disposes it when it returns null or throws.
        var lifetime = new ExploreSourceLifetime(Snapshot);
#pragma warning restore CA2000
        var scope = await ArchiveScope.OpenFolderArchiveAsync(lifetime, fullPath, progress, token)
            .ConfigureAwait(false);
        if (scope is not null && !await KeepAsync(scope).ConfigureAwait(false))
        {
            throw new OperationCanceledException(token);
        }

        return scope;
    }

    /// <summary>Hands a new scope to the tree, or retires it when the tree is closing.</summary>
    /// <param name="scope">A scope just opened.</param>
    /// <returns>True when the tree owns the scope now.</returns>
    private async Task<bool> KeepAsync(ArchiveScope scope)
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _scopes.Add(scope);
                return true;
            }
        }

        await scope.DisposeAsync().ConfigureAwait(false);
        return false;
    }

    /// <summary>Retires a scope the tree still owns; one already taken by disposal is left to it.</summary>
    /// <param name="scope">A scope the tree kept.</param>
    /// <returns>Completion after the scope is retired.</returns>
    private async Task ReleaseAsync(ArchiveScope scope)
    {
        bool owned;
        lock (_gate)
        {
            owned = _scopes.Remove(scope);
        }

        if (owned)
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Ends an open: only the newest open of a live tree may change the node. Its index entries join the tree; a
    ///     superseded open's new scope is retired, and a canceled newest open leaves the node to be opened again.
    /// </summary>
    /// <param name="node">The node opened.</param>
    /// <param name="attempt">This open's identity.</param>
    /// <param name="work">The worker task, which no longer needs waiting for.</param>
    /// <param name="opened">The listed level, when the worker succeeded.</param>
    /// <param name="canceled">Whether the open was canceled.</param>
    /// <returns>True when the caller records the outcome on the node; false when the open was given up.</returns>
    private async Task<bool> SettleAsync(BrowseNode node, object attempt, Task work, BrowseOpenedLevel? opened,
        bool canceled)
    {
        bool newest;
        bool live;
        lock (_gate)
        {
            _opening.Remove(work);
            newest = _attempts.TryGetValue(node, out var latest) && ReferenceEquals(latest, attempt);
            live = !_disposed && !canceled;
            if (newest)
            {
                _attempts.Remove(node);
            }

            if (newest && live && opened is not null)
            {
                AddPaths(opened.Paths);
            }
        }

        if (newest && live)
        {
            return true;
        }

        if (opened?.NewScope is { } stale)
        {
            await ReleaseAsync(stale).ConfigureAwait(true);
        }

        if (newest)
        {
            node.SetPending(BrowseChildState.NotLoaded);
        }

        return false;
    }

    /// <summary>Whether a node belongs to this tree.</summary>
    /// <param name="node">Any node.</param>
    /// <returns>True when the node's parents reach the root.</returns>
    internal bool Owns(BrowseNode node)
    {
        for (BrowseNode? current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, Root))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds nodes to the path index; the first node of a path keeps it. Call under the gate or while building.</summary>
    /// <param name="paths">Paths from the source root and their nodes, in listed order.</param>
    private void AddPaths(IEnumerable<KeyValuePair<string, BrowseNode>> paths)
    {
        foreach (var (path, node) in paths)
        {
            _index.TryAdd(path, node);
        }
    }

    /// <summary>Closes the tree to new opens, cancels and waits for opens in progress, then retires the scopes.</summary>
    /// <returns>Completion; collected retirement failures are rethrown together.</returns>
    private async Task DisposeCoreAsync()
    {
        Task[] opening;
        lock (_gate)
        {
            _disposed = true;
            opening = [.. _opening];
        }

        await _closing.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(opening).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Each open reports its own outcome to its caller; here only its end matters.
        }

        List<Exception> failures = [];
        try
        {
            // Members first: a container inside an archive holds that archive scope's lease.
            await Members.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failures.Add(error);
        }

        ArchiveScope[] scopes;
        lock (_gate)
        {
            scopes = [.. _scopes];
            _scopes.Clear();
        }

        for (var index = scopes.Length - 1; index >= 0; index--)
        {
            try
            {
                await scopes[index].DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        _closing.Dispose();
        if (failures.Count > 0)
        {
            throw new AggregateException("Files could not close the archives it opened.", failures);
        }
    }
}
