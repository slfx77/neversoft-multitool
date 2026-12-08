// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     What listing one container's members opened, with its own <see cref="ExploreSourceLifetime" />: the members
///     are listed long after the source's and the entered archives' scans completed, and a completed lifetime
///     registers nothing. So each listing gets a new lifetime, lets the provider register its resources there,
///     completes that scan, and hands the scope to the tree, which retires it.
/// </summary>
/// <remarks>
///     A container inside an entered archive also holds that archive scope's lease, released after the scope's own
///     resources, so the archive stays open while a member is read. Create and complete on one worker; afterwards
///     any thread may take a lease.
/// </remarks>
internal sealed class MemberScope : IAsyncDisposable
{
    private readonly MediaInputOwner _owner;
    private bool _disposed;

    /// <summary>Starts a scope whose lifetime is still scanning.</summary>
    /// <param name="snapshot">The tree's source generation.</param>
    /// <param name="containerLease">The lease of the entered archive the container is an entry of, or null for a loose file.</param>
    /// <exception cref="ArgumentNullException">The snapshot is null.</exception>
    /// <exception cref="InvalidOperationException">The snapshot was already replaced.</exception>
    internal MemberScope(BrowserSnapshot snapshot, MediaInputLease? containerLease)
    {
        Lifetime = new ExploreSourceLifetime(snapshot);
        _owner = containerLease is null
            ? new MediaInputOwner(Lifetime)
            : new MediaInputOwner(Lifetime, containerLease);
    }

    /// <summary>The lifetime the provider registers on until <see cref="Complete" />.</summary>
    public ExploreSourceLifetime Lifetime { get; }

    /// <summary>Completes the scan: nothing is registered afterwards, and readers may take leases.</summary>
    /// <exception cref="InvalidOperationException">The scan was already completed.</exception>
    /// <exception cref="OperationCanceledException">The source was replaced.</exception>
    public void Complete() => Lifetime.CompleteScan();

    /// <summary>A lease that keeps the scope's resources, and the container's archive, until the holder disposes it.</summary>
    /// <returns>The lease.</returns>
    /// <exception cref="ObjectDisposedException">The scope was disposed.</exception>
    /// <exception cref="OperationCanceledException">The source was replaced.</exception>
    public MediaInputLease AcquireLease()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Lifetime.Snapshot.CancellationToken.ThrowIfCancellationRequested();
        return _owner.AcquireLease();
    }

    /// <summary>Retires the lifetime (its resources, then its source lease), then releases the container's archive.</summary>
    /// <returns>Completion, or the last reader's lease completes it.</returns>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _owner.DisposeAsync();
    }
}
