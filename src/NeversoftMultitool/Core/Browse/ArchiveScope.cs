// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     One root archive entered in Files, with its own <see cref="ExploreSourceLifetime" />: the root (a physical
///     archive opened from the selected folder, or the archive opened as the source) and every archive nested in it,
///     opened breadth first before the scan is completed. After that nothing is opened or registered on the lifetime:
///     entering a nested archive only looks up the archive this scope already holds, and reading an entry takes a
///     lease.
/// </summary>
/// <remarks>
///     The scope owns its lifetime: disposing it retires the nested archives, a root opened from a folder and the
///     source lease, after the last reader's lease. Immutable once opened, so any thread may look up and list.
/// </remarks>
internal sealed class ArchiveScope : IAsyncDisposable
{
    private const long ProgressIntervalMilliseconds = 100;
    private const string RetirementFailureKey = "ArchiveScope.RetirementFailure";

    private readonly Dictionary<(IArchiveFileSystem Parent, ArchiveEntry Entry), IArchiveFileSystem> _nested;

    /// <summary>Adopts a completed scan.</summary>
    /// <param name="lifetime">The completed lifetime that owns the archives.</param>
    /// <param name="root">The root archive.</param>
    /// <param name="nested">Each opened nested archive by its parent archive and entry.</param>
    private ArchiveScope(ExploreSourceLifetime lifetime, IArchiveFileSystem root,
        Dictionary<(IArchiveFileSystem Parent, ArchiveEntry Entry), IArchiveFileSystem> nested)
    {
        Lifetime = lifetime;
        Root = root;
        _nested = nested;
    }

    /// <summary>The completed lifetime that keeps the archives open.</summary>
    public ExploreSourceLifetime Lifetime { get; }

    /// <summary>The entered root archive.</summary>
    public IArchiveFileSystem Root { get; }

    /// <summary>How many nested archives the scope opened.</summary>
    public int NestedCount => _nested.Count;

    /// <summary>
    ///     Opens a physical archive of any family inside the selected folder, then every archive nested in it, and
    ///     completes the scan. Runs off the calling thread.
    /// </summary>
    /// <param name="lifetime">A new lifetime over the folder source; the scope takes ownership of it.</param>
    /// <param name="fullPath">The physical archive's full path inside the folder.</param>
    /// <param name="progress">Receives the nested archive being opened ("CD.WAD::pre/Ap.pre"), at most ten times a second.</param>
    /// <param name="cancellationToken">Stops opening; the source's retirement stops it as well.</param>
    /// <returns>The scope, or null when the file is not an archive the archive filesystem opens.</returns>
    /// <remarks>When null is returned or an exception is thrown, the lifetime has been disposed.</remarks>
    /// <exception cref="ArgumentNullException">The lifetime or path is null.</exception>
    /// <exception cref="OperationCanceledException">Opening was canceled or the source retired.</exception>
    public static Task<ArchiveScope?> OpenFolderArchiveAsync(ExploreSourceLifetime lifetime, string fullPath,
        IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fullPath);
        return OpenAsync(lifetime, (owner, token) => owner.OpenFolderFileSystem(fullPath, token), progress,
            cancellationToken);
    }

    /// <summary>
    ///     Borrows the archive opened as the source, opens every archive nested in it and completes the scan. Runs
    ///     off the calling thread.
    /// </summary>
    /// <param name="lifetime">A new lifetime over the archive source; the scope takes ownership of it.</param>
    /// <param name="progress">Receives the nested archive being opened, at most ten times a second.</param>
    /// <param name="cancellationToken">Stops opening; the source's retirement stops it as well.</param>
    /// <returns>The scope, or null for a plain file opened as the source (no archive to enter).</returns>
    /// <remarks>When null is returned or an exception is thrown, the lifetime has been disposed.</remarks>
    /// <exception cref="ArgumentNullException">The lifetime is null.</exception>
    /// <exception cref="OperationCanceledException">Opening was canceled or the source retired.</exception>
    public static Task<ArchiveScope?> OpenSourceArchiveAsync(ExploreSourceLifetime lifetime,
        IProgress<string>? progress, CancellationToken cancellationToken) =>
        OpenAsync(lifetime, static (owner, _) => owner.BorrowFileSystem(), progress, cancellationToken);

    /// <summary>The nested archive this scope opened for an entry, without opening anything.</summary>
    /// <param name="parent">The root or a nested archive of this scope.</param>
    /// <param name="entry">An entry of that archive.</param>
    /// <returns>The nested archive, or null when the entry is not an archive the scope could open.</returns>
    /// <exception cref="ArgumentNullException">The parent or entry is null.</exception>
    public IArchiveFileSystem? NestedOf(IArchiveFileSystem parent, ArchiveEntry entry)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(entry);
        return _nested.GetValueOrDefault((parent, entry));
    }

    /// <summary>
    ///     Lists one archive of this scope as a level's children: entries under the folders their paths name, each
    ///     classified by name; an entry this scope opened as a nested archive is an Archive, and an archive name that
    ///     did not open is a File, so nothing looks enterable that cannot be entered.
    /// </summary>
    /// <param name="level">The node that shows the archive: the source root or an archive node.</param>
    /// <param name="archive">The root or a nested archive of this scope.</param>
    /// <param name="classifier">The name classifier.</param>
    /// <param name="cancellationToken">Stops a long listing.</param>
    /// <returns>The builder holding the new nodes; complete it to sort the new folders.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">The listing was canceled.</exception>
    public BrowseLevelBuilder ListLevel(BrowseNode level, IArchiveFileSystem archive, BrowseClassifier classifier,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(level);
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(classifier);
        var builder = new BrowseLevelBuilder(level, StringComparer.OrdinalIgnoreCase);
        var entries = archive.Entries;
        for (var index = 0; index < entries.Count; index++)
        {
            if (index % 1024 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var entry = entries[index];
            var parent = builder.Place(BrowseLevelBuilder.NormalizeEntryPath(entry.FullName), out var name,
                out var path);
            var classification = classifier.Classify(name);
            var kind = NestedOf(archive, entry) is not null ? BrowseNodeKind.Archive
                : classification.Kind == BrowseNodeKind.Archive ? BrowseNodeKind.File
                : classification.Kind;
            builder.Add(new BrowseNode(name, path, classification with { Kind = kind }, entry.Size, parent,
                new ArchiveEntryOrigin(this, archive, entry)));
        }

        return builder;
    }

    /// <summary>The entry's identity, the same one the other Explore views use; opens and registers nothing.</summary>
    /// <param name="fileSystem">The root or a nested archive of this scope.</param>
    /// <param name="entry">An entry of that archive.</param>
    /// <returns>The occurrence-qualified reference.</returns>
    /// <exception cref="ArgumentException">The archive or entry does not belong to this scope.</exception>
    /// <exception cref="ObjectDisposedException">The scope was disposed.</exception>
    /// <exception cref="OperationCanceledException">The source was replaced.</exception>
    public AssetReference GetReference(IArchiveFileSystem fileSystem, ArchiveEntry entry) =>
        Lifetime.GetReference(fileSystem, entry);

    /// <summary>A lease that keeps every archive of the scope open until the holder disposes it.</summary>
    /// <returns>The lease.</returns>
    /// <exception cref="ObjectDisposedException">The scope was disposed.</exception>
    /// <exception cref="OperationCanceledException">The source was replaced.</exception>
    public MediaInputLease AcquireLease() => Lifetime.AcquireLease();

    /// <summary>Retires the lifetime: nested archives, a root opened from a folder, then the source lease.</summary>
    /// <returns>Completion, or the last reader's lease completes it.</returns>
    public ValueTask DisposeAsync() => Lifetime.DisposeAsync();

    /// <summary>Opens the root and its nested archives on a worker; disposes the lifetime when nothing is returned.</summary>
    /// <param name="lifetime">The lifetime the scope takes ownership of.</param>
    /// <param name="openRoot">Opens or borrows the root through the lifetime.</param>
    /// <param name="progress">Receives the nested archive being opened.</param>
    /// <param name="cancellationToken">Stops opening.</param>
    /// <returns>The scope, or null when there is no root archive.</returns>
    private static async Task<ArchiveScope?> OpenAsync(ExploreSourceLifetime lifetime,
        Func<ExploreSourceLifetime, CancellationToken, IArchiveFileSystem?> openRoot, IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        ArchiveScope? scope;
        try
        {
            scope = await Task.Run(() => Open(lifetime, openRoot, progress, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            await RetireAfterFailureAsync(lifetime, failure).ConfigureAwait(false);
            throw;
        }

        if (scope is null)
        {
            await lifetime.DisposeAsync().ConfigureAwait(false);
        }

        return scope;
    }

    /// <summary>Opens the root, then breadth first every nestable entry within the nesting limit, then completes the scan.</summary>
    /// <param name="lifetime">The lifetime, still scanning.</param>
    /// <param name="openRoot">Opens or borrows the root.</param>
    /// <param name="progress">Receives the nested archive being opened.</param>
    /// <param name="token">Stops opening.</param>
    /// <returns>The completed scope, or null when there is no root archive.</returns>
    private static ArchiveScope? Open(ExploreSourceLifetime lifetime,
        Func<ExploreSourceLifetime, CancellationToken, IArchiveFileSystem?> openRoot, IProgress<string>? progress,
        CancellationToken token)
    {
        if (openRoot(lifetime, token) is not { } root)
        {
            return null;
        }

        var nested = new Dictionary<(IArchiveFileSystem Parent, ArchiveEntry Entry), IArchiveFileSystem>();
        var pending = new Queue<IArchiveFileSystem>();
        pending.Enqueue(root);
        var reported = Environment.TickCount64 - ProgressIntervalMilliseconds;
        while (pending.TryDequeue(out var parent))
        {
            if (parent.NestingDepth >= ArchiveFileSystem.MaxNestingDepth)
            {
                continue;
            }

            foreach (var entry in parent.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (!ArchiveTypeDetector.CanNest(entry.Name))
                {
                    continue;
                }

                var now = Environment.TickCount64;
                if (progress is not null && now - reported >= ProgressIntervalMilliseconds)
                {
                    reported = now;
                    progress.Report(parent.DisplayPath + "::" + entry.FullName);
                }

                if (lifetime.OpenNested(parent, entry, token) is { } child)
                {
                    nested.Add((parent, entry), child);
                    pending.Enqueue(child);
                }
            }
        }

        lifetime.CompleteScan();
        return new ArchiveScope(lifetime, root, nested);
    }

    /// <summary>Retires a lifetime whose scan failed or was canceled; a retirement failure is kept on the original error.</summary>
    /// <param name="lifetime">The lifetime to retire.</param>
    /// <param name="failure">The error that stopped the scan, which the caller rethrows.</param>
    /// <returns>Completion after the retirement attempt.</returns>
    private static async Task RetireAfterFailureAsync(ExploreSourceLifetime lifetime, Exception failure)
    {
        try
        {
            await lifetime.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception cleanup) when (!ReferenceEquals(cleanup, failure))
        {
            failure.Data[RetirementFailureKey] = cleanup;
        }
    }
}
