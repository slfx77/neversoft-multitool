// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     The leases a long-running reader of Files nodes holds, one per place the bytes come from: the source
///     generation for loose files, each entered archive's scope, each container's member scope. A thumbnail loader
///     owns one set as its input: a lease is taken when the first tile of a scope asks for a picture, and all are
///     released when the loader has drained its workers.
/// </summary>
/// <remarks>
///     <see cref="Hold" /> runs on the thread that reads the tree; disposal may run on any thread. A lease that
///     fails to release stays in the set, so a later disposal tries it again.
/// </remarks>
internal sealed class BrowseLeaseSet : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<object, MediaInputLease> _leases = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    /// <summary>How many leases are held.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _leases.Count;
            }
        }
    }

    /// <summary>Keeps a node's bytes readable until this set is disposed.</summary>
    /// <param name="node">A file, container or member node.</param>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <returns>
    ///     True when the node's scope is held, now or from an earlier call. False for a folder, a scope the tree no
    ///     longer owns, a source that is closing, and after disposal: the node is then not read.
    /// </returns>
    /// <exception cref="ArgumentNullException">The node or tree is null.</exception>
    public bool Hold(BrowseNode node, BrowseTree tree)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(tree);
        object? key = node.Origin switch
        {
            SourceEntryOrigin => tree.Snapshot,
            ArchiveEntryOrigin entry => entry.Scope,
            MemberOrigin member => member.Scope,
            _ => null
        };
        if (key is null)
        {
            return false;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            if (_leases.ContainsKey(key))
            {
                return true;
            }

            MediaInputLease? lease;
            try
            {
                lease = BrowseAssetSources.AcquireLease(node, tree);
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                              or InvalidOperationException)
            {
                // The source is closing or was replaced; nothing of it is read any more.
                return false;
            }

            if (lease is null)
            {
                return false;
            }

            _leases.Add(key, lease);
            return true;
        }
    }

    /// <summary>Releases every lease; nothing is held afterwards.</summary>
    /// <returns>Completion after every lease was visited.</returns>
    /// <exception cref="AggregateException">One or more leases did not release; they stay held for another call.</exception>
    public async ValueTask DisposeAsync()
    {
        KeyValuePair<object, MediaInputLease>[] held;
        lock (_gate)
        {
            _disposed = true;
            held = [.. _leases];
        }

        List<Exception> failures = [];
        foreach (var (key, lease) in held)
        {
            try
            {
                await lease.DisposeAsync().ConfigureAwait(false);
                lock (_gate)
                {
                    _leases.Remove(key);
                }
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("Files could not release every lease of its tile pictures.", failures);
        }
    }
}
