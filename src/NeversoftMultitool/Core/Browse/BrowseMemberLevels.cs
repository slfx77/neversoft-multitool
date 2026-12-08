// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The container files of one tree: lists a claimed file's members when it is activated (a PSX's textures) and
///     adopts them as the file's children, so the file is entered like a folder and Up leaves it. A file with fewer
///     than two members is not entered and stays the file it was.
/// </summary>
/// <remarks>
///     Each listing gets its own <see cref="MemberScope" />, a new lifetime the provider registers on before its scan
///     completes, because the source's and the entered archives' lifetimes completed long before and register
///     nothing. This class owns the scopes; the tree disposes it, which retires them after any listing in progress
///     settles. Call <see cref="LoadAsync" /> on the context that reads the tree: it adopts the children there.
/// </remarks>
internal sealed class BrowseMemberLevels : IAsyncDisposable
{
    /// <summary>The reason a claimed file with fewer than two members gives; it is not shown to the person.</summary>
    internal static readonly DocumentText NotAContainer = DocumentText.Resource("Files.Reason.NotContainer");

    private readonly Dictionary<BrowseNode, object> _attempts = new(ReferenceEqualityComparer.Instance);
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, BrowseNode> _index;
    private readonly HashSet<Task> _loading = [];
    private readonly List<MemberScope> _scopes = [];
    private readonly BrowseTree _tree;
    private Task? _disposal;
    private bool _disposed;

    /// <summary>Starts without containers.</summary>
    /// <param name="tree">The tree whose files are listed.</param>
    /// <exception cref="ArgumentNullException">The tree is null.</exception>
    internal BrowseMemberLevels(BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        _tree = tree;
        _index = new Dictionary<string, BrowseNode>(tree.Snapshot.Source.PathComparer);
    }

    /// <summary>How many member scopes are owned now; tests read it to see that superseded listings retire theirs.</summary>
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

    /// <summary>Finds a member by its path from the source root, such as "Psx/Ps1/items.psx/shirt".</summary>
    /// <param name="path">A '/'-separated path, already trimmed.</param>
    /// <returns>The member, or null when no listed container has such a member.</returns>
    /// <exception cref="ArgumentNullException">The path is null.</exception>
    public BrowseNode? Find(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        lock (_gate)
        {
            return _index.GetValueOrDefault(path);
        }
    }

    /// <summary>Whether a member scope is still owned, so its members may be read; false once disposed.</summary>
    /// <param name="scope">The scope of a member's origin.</param>
    /// <returns>True while the scope is owned.</returns>
    /// <exception cref="ArgumentNullException">The scope is null.</exception>
    public bool Holds(MemberScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        lock (_gate)
        {
            return !_disposed && _scopes.Contains(scope);
        }
    }

    /// <summary>
    ///     Lists a claimed file's members and adopts them as its children, or records why it is not entered.
    /// </summary>
    /// <param name="file">A node <see cref="BrowseNavigation.OpensAsContainer" /> accepts.</param>
    /// <param name="cancellationToken">Stops the listing; disposal and the source's retirement stop it too.</param>
    /// <returns>Completion once the node is Loaded or Failed; a loaded or failed node returns at once.</returns>
    /// <remarks>
    ///     With two or more members the file becomes a Container whose children are Members, in the provider's order.
    ///     With fewer it stays a File, Failed with <see cref="NotAContainer" />, which is not reported. A provider
    ///     error leaves the kind and records the error's text. Failures are recorded on the node, not thrown. Only
    ///     the newest listing of a node changes it.
    /// </remarks>
    /// <exception cref="ArgumentNullException">The node is null.</exception>
    /// <exception cref="ArgumentException">No provider claims the node, or it belongs to another tree.</exception>
    /// <exception cref="ObjectDisposedException">The tree was disposed.</exception>
    /// <exception cref="OperationCanceledException">
    ///     The listing was canceled or superseded by a newer one, or the tree or source closed; the node can be
    ///     listed again.
    /// </exception>
    public async Task LoadAsync(BrowseNode file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (BrowseNavigation.CanShow(file))
        {
            return;
        }

        if (!BrowseNavigation.OpensAsContainer(file))
        {
            if (file.ChildState == BrowseChildState.Failed)
            {
                return;
            }

            throw new ArgumentException("Only a file a member provider claims can be listed.", nameof(file));
        }

        if (!_tree.Owns(file))
        {
            throw new ArgumentException("The file belongs to another tree.", nameof(file));
        }

        var provider = file.MemberProvider!;
        var attempt = new object();
        // The lease is taken here, where the tree is read; the worker only reads under it and gives it to the scope.
        var containerLease = AcquireContainerLease(file);
        CancellationTokenSource? linked = null;
        Task<Listed?>? work = null;
        lock (_gate)
        {
            if (!_disposed)
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token,
                    _tree.Snapshot.CancellationToken);
                var token = linked.Token;
                // Not canceled before it starts: the worker is what releases the lease.
                work = Task.Run(() => ListAsync(file, provider, containerLease, token), CancellationToken.None);
                _loading.Add(work);
                _attempts[file] = attempt;
            }
        }

        if (work is null || linked is null)
        {
            if (containerLease is not null)
            {
                await containerLease.DisposeAsync().ConfigureAwait(true);
            }

            throw new ObjectDisposedException(nameof(BrowseMemberLevels));
        }

        file.SetPending(BrowseChildState.Loading);
        Listed? listed = null;
        Exception? failure = null;
        try
        {
            // Resume where the tree is read: the node changes there.
            listed = await work.ConfigureAwait(true);
        }
        catch (Exception error)
        {
            failure = error;
        }

        var canceled = linked.IsCancellationRequested || failure is OperationCanceledException;
        linked.Dispose();
        if (!await SettleAsync(file, attempt, work, listed, canceled).ConfigureAwait(true))
        {
            throw new OperationCanceledException(cancellationToken.IsCancellationRequested
                ? cancellationToken
                : CancellationToken.None);
        }

        if (failure is not null)
        {
            file.SetPending(BrowseChildState.Failed, DocumentText.Raw(failure.Message));
        }
        else if (listed is null)
        {
            file.SetPending(BrowseChildState.Failed, NotAContainer);
        }
        else
        {
            file.Kind = BrowseNodeKind.Container;
            // Members keep the provider's order.
            file.AdoptOrderedChildren(listed.Children);
        }
    }

    /// <summary>Waits for listings in progress, then retires every member scope, newest first.</summary>
    /// <returns>The same task on every call.</returns>
    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    /// <summary>The entered archive's lease for a container that is an archive entry; a loose file needs none.</summary>
    /// <param name="file">The container file.</param>
    /// <returns>The lease, or null for a loose file or an archive the tree no longer holds.</returns>
    /// <exception cref="OperationCanceledException">The archive's scope closed or the source was replaced.</exception>
    private MediaInputLease? AcquireContainerLease(BrowseNode file)
    {
        if (file.Origin is not ArchiveEntryOrigin)
        {
            return null;
        }

        try
        {
            return BrowseAssetSources.AcquireLease(file, _tree);
        }
        catch (ObjectDisposedException)
        {
            // The scope retires with its tree: the activation is given up, as a closing source gives it up.
            throw new OperationCanceledException();
        }
    }

    /// <summary>
    ///     Runs on a worker: asks the provider for the members under a new scope, completes its scan and makes the
    ///     member nodes. The scope is retired here when the file is not entered or the listing fails.
    /// </summary>
    /// <param name="file">The container file.</param>
    /// <param name="provider">The provider that claimed it.</param>
    /// <param name="containerLease">The entered archive's lease for an archive entry, which the scope takes over; else null.</param>
    /// <param name="token">Stops the listing.</param>
    /// <returns>The members and their scope, which this class now owns; null for fewer than two members or no bytes.</returns>
    private async Task<Listed?> ListAsync(BrowseNode file, IBrowseMemberProvider provider,
        MediaInputLease? containerLease, CancellationToken token)
    {
        MemberScope scope;
        try
        {
            token.ThrowIfCancellationRequested();
            scope = new MemberScope(_tree.Snapshot, containerLease);
        }
        catch
        {
            if (containerLease is not null)
            {
                await containerLease.DisposeAsync().ConfigureAwait(false);
            }

            throw;
        }

        try
        {
            if (BrowseAssetSources.Create(file, _tree) is not { } source)
            {
                await scope.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            var rows = provider.List(new BrowseMemberRequest(file, source, scope.Lifetime), token);
            token.ThrowIfCancellationRequested();
            scope.Complete();
            if (rows.Count < 2)
            {
                await scope.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            var listed = Build(file, rows, scope);
            if (!await KeepAsync(scope).ConfigureAwait(false))
            {
                throw new OperationCanceledException(token);
            }

            return listed;
        }
        catch
        {
            await ReleaseAsync(scope, owned: false).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Makes the member nodes of a container in the provider's order.</summary>
    /// <param name="file">The container file.</param>
    /// <param name="rows">The provider's rows.</param>
    /// <param name="scope">The listing's scope.</param>
    /// <returns>The children and their paths; a repeated name gets its position in its path, so paths stay distinct.</returns>
    private static Listed Build(BrowseNode file, IReadOnlyList<BrowseMemberRow> rows, MemberScope scope)
    {
        var children = new BrowseNode[rows.Count];
        var paths = new KeyValuePair<string, BrowseNode>[rows.Count];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < children.Length; index++)
        {
            var row = rows[index];
            var segment = row.Name.Replace('/', '_').Replace('\\', '_');
            if (segment.Length == 0 || !names.Add(segment))
            {
                segment = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{segment}#{index}");
                names.Add(segment);
            }

            var path = file.Path.Length == 0 ? segment : file.Path + "/" + segment;
            var child = new BrowseNode(row.Name, path,
                new BrowseClassification(BrowseNodeKind.Member, row.Media, false), row.Size, file,
                new MemberOrigin(file, index, row.Item, scope));
            children[index] = child;
            paths[index] = new KeyValuePair<string, BrowseNode>(path, child);
        }

        return new Listed(scope, children, paths);
    }

    /// <summary>Takes ownership of a new scope, or retires it when this class is closing.</summary>
    /// <param name="scope">A scope whose scan completed.</param>
    /// <returns>True when the scope is owned now.</returns>
    private async Task<bool> KeepAsync(MemberScope scope)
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

    /// <summary>Retires a scope: one that was never kept, or a kept one unless disposal already took it.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="owned">Whether the scope was kept; a kept scope is retired only while it is still owned.</param>
    /// <returns>Completion after the scope is retired.</returns>
    private async Task ReleaseAsync(MemberScope scope, bool owned)
    {
        bool removed;
        lock (_gate)
        {
            removed = _scopes.Remove(scope);
        }

        if (removed || !owned)
        {
            // Disposing a scope twice is harmless: its owner retires once.
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Ends a listing: only the newest listing of a live tree may change the node. Its members join the path
    ///     index; a superseded listing's scope is retired, and a canceled newest listing leaves the node to be
    ///     listed again.
    /// </summary>
    /// <param name="node">The file listed.</param>
    /// <param name="attempt">This listing's identity.</param>
    /// <param name="work">The worker task, which no longer needs waiting for.</param>
    /// <param name="listed">The members, when the worker succeeded with two or more.</param>
    /// <param name="canceled">Whether the listing was canceled.</param>
    /// <returns>True when the caller records the outcome on the node; false when the listing was given up.</returns>
    private async Task<bool> SettleAsync(BrowseNode node, object attempt, Task work, Listed? listed, bool canceled)
    {
        bool newest;
        bool live;
        lock (_gate)
        {
            _loading.Remove(work);
            newest = _attempts.TryGetValue(node, out var latest) && ReferenceEquals(latest, attempt);
            live = !_disposed && !canceled;
            if (newest)
            {
                _attempts.Remove(node);
            }

            if (newest && live && listed is not null)
            {
                foreach (var (path, member) in listed.Paths)
                {
                    _index.TryAdd(path, member);
                }
            }
        }

        if (newest && live)
        {
            return true;
        }

        if (listed is not null)
        {
            await ReleaseAsync(listed.Scope, owned: true).ConfigureAwait(true);
        }

        if (newest)
        {
            node.SetPending(BrowseChildState.NotLoaded);
        }

        return false;
    }

    /// <summary>Closes to new listings, cancels and waits for listings in progress, then retires the scopes.</summary>
    /// <returns>Completion; collected retirement failures are rethrown together.</returns>
    private async Task DisposeCoreAsync()
    {
        Task[] loading;
        lock (_gate)
        {
            _disposed = true;
            loading = [.. _loading];
        }

        await _closing.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(loading).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Each listing reports its own outcome to its caller; here only its end matters.
        }

        MemberScope[] scopes;
        lock (_gate)
        {
            scopes = [.. _scopes];
            _scopes.Clear();
        }

        List<Exception> failures = [];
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
            throw new AggregateException("Files could not close the containers it listed.", failures);
        }
    }

    /// <summary>A container listed on a worker, waiting to be adopted where the tree is read.</summary>
    /// <param name="Scope">The listing's scope, which this class already owns.</param>
    /// <param name="Children">The member nodes in the provider's order.</param>
    /// <param name="Paths">Each member's path from the source root.</param>
    private sealed record Listed(MemberScope Scope, BrowseNode[] Children,
        IReadOnlyList<KeyValuePair<string, BrowseNode>> Paths);
}
