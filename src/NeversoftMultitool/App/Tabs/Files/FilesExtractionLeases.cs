// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Browse;

namespace NeversoftMultitool;

/// <summary>
///     The leases of the parts of one Extract that run after the texture export (the copies, the bitmap, audio and
///     video conversions), taken when Extract is pressed, so a source change during an earlier part drops nothing
///     behind it, which then runs without showing on the new source's page. A part takes its leases as it starts
///     (<see cref="TryTake" />) and releases them even when it is refused; the leases no part took are released at the
///     end (<see cref="DisposeAsync" />). The texture export takes its own leases as it starts.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class FilesExtractionLeases : IAsyncDisposable
{
    private readonly Dictionary<object, BrowseLeaseSet> _held = new(ReferenceEqualityComparer.Instance);
    private readonly List<BrowseLeaseSet> _untaken = [];

    /// <summary>Starts with no leases.</summary>
    private FilesExtractionLeases()
    {
    }

    /// <summary>Takes the leases of each part's files on the thread that reads the tree.</summary>
    /// <param name="plan">The Extract's parts.</param>
    /// <returns>The leases; a part whose scope the tree no longer holds has none, and does not run.</returns>
    /// <exception cref="ArgumentNullException">The plan is null.</exception>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The leases are released by DisposeAsync or by the part that takes them.")]
    internal static FilesExtractionLeases Hold(FilesExtractionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var leases = new FilesExtractionLeases();
        leases.Add(plan.Originals, plan.Originals?.Tree, plan.Originals?.Files);
        leases.Add(plan.Bitmaps, plan.Bitmaps?.Tree, plan.Bitmaps?.Files);
        leases.Add(plan.Audio, plan.Audio?.Tree, plan.Audio?.Files);
        leases.Add(plan.Videos, plan.Videos?.Tree, plan.Videos?.Files);
        return leases;
    }

    /// <summary>Hands a part its leases, which it releases from then on.</summary>
    /// <param name="part">The part.</param>
    /// <param name="leases">The part's leases.</param>
    /// <returns>False when the part's scope was gone when Extract was pressed, so it does not run.</returns>
    /// <exception cref="ArgumentNullException">The part is null.</exception>
    internal bool TryTake(object part, [NotNullWhen(true)] out BrowseLeaseSet? leases)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (!_held.Remove(part, out leases))
        {
            return false;
        }

        _untaken.Remove(leases);
        return true;
    }

    /// <summary>Releases the leases no part took; a failure is traced.</summary>
    /// <returns>Completion after every release.</returns>
    public async ValueTask DisposeAsync()
    {
        BrowseLeaseSet[] untaken = [.. _untaken];
        _untaken.Clear();
        _held.Clear();
        foreach (var leases in untaken)
        {
            try
            {
                await leases.DisposeAsync();
            }
            catch (Exception error)
            {
                Trace.TraceError("Leases of a stopped Extract could not be released: {0}", error);
            }
        }
    }

    /// <summary>Takes the leases of one part's files.</summary>
    /// <param name="part">The part, or null when it has no files.</param>
    /// <param name="tree">The tree its files belong to.</param>
    /// <param name="files">Its files.</param>
    private void Add(object? part, BrowseTree? tree, IReadOnlyList<BrowseNode>? files)
    {
        if (part is null || tree is null || files is null)
        {
            return;
        }

        var leases = new BrowseLeaseSet();
        _untaken.Add(leases);
        if (files.All(file => leases.Hold(file, tree)))
        {
            _held.Add(part, leases);
        }

        // Otherwise a scope the tree no longer holds: the source is closing, and these files are not read.
    }
}
