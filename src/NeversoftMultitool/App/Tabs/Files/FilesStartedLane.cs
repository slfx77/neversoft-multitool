// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Browse;
using Slfx77.Multitool.WinUI.Images;

namespace NeversoftMultitool;

/// <summary>
///     One started lane of <see cref="FilesThumbnails" /> for the shown tree: its loader, which owns the producer and
///     the lease set, and the nodes its producer declined, which the next lane with one of their media draws.
/// </summary>
/// <remarks>Use on the UI thread; the loader's worker reads only <see cref="Index" /> and <see cref="Producer" />.</remarks>
/// <param name="index">The lane's index in the registered order.</param>
/// <param name="loader">The lane's loader.</param>
/// <param name="producer">The lane's producer, disposed by the loader.</param>
/// <param name="leases">The lane's leases, released by the loader after the producer.</param>
internal sealed class FilesStartedLane(int index, ThumbnailLoader<BrowseNode> loader,
    IFilesThumbnailProducer producer, BrowseLeaseSet leases)
{
    /// <summary>The lane's index in the registered order.</summary>
    public int Index { get; } = index;

    /// <summary>The nodes this lane's producer declined, at once or after reading them.</summary>
    public HashSet<BrowseNode> Declined { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The lane's loader.</summary>
    public ThumbnailLoader<BrowseNode> Loader { get; } = loader;

    /// <summary>The lane's producer.</summary>
    public IFilesThumbnailProducer Producer { get; } = producer;

    /// <summary>The scopes the lane reads.</summary>
    public BrowseLeaseSet Leases { get; } = leases;

    /// <summary>Counts refreshes, so only the newest one starts a session.</summary>
    public long Refreshes { get; set; }
}
