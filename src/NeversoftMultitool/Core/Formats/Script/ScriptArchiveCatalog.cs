using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>
///     Bounded breadth-first script browser over a root archive and its nested
///     archives. The catalog owns every archive filesystem it opens; callers must
///     keep it alive until all candidate bytes have been parsed, then dispose it.
/// </summary>
internal sealed class ScriptArchiveCatalog : IDisposable
{
    private static readonly HashSet<string> EnumerableArchiveExtensions =
    [
        ".wad", ".pre", ".prx", ".prd", ".prf", ".prg",
        ".pkr", ".ddx", ".bon", ".pak", ".apk", ".zip", ".cut", ".z64"
    ];

    private readonly MediaInputOwner _inputs;
    private bool _disposed;

    /// <summary>Retains original archives for ordered, explicitly retryable disposal.</summary>
    /// <param name="ownedFileSystems">Archives registered in discovery order.</param>
    /// <param name="candidates">Deferred metadata published by the completed discovery.</param>
    private ScriptArchiveCatalog(
        List<IArchiveFileSystem> ownedFileSystems,
        IReadOnlyList<ScriptAssetCandidate> candidates)
    {
        _inputs = new MediaInputOwner(CreateRetirementResources(ownedFileSystems));
        Candidates = candidates;
    }

    /// <summary>
    ///     Final suffixes accepted by FileOpenPicker. Platform suffixes reach
    ///     compound archives such as scripts.pak.wpc; archive content is still
    ///     validated by <see cref="ArchiveFileSystem" /> after selection.
    /// </summary>
    public static IReadOnlyList<string> PickerExtensions { get; } =
        ArchiveTypeDetector.ArchiveExtensions
            .Where(EnumerableArchiveExtensions.Contains)
            .Concat([".ps2", ".wpc", ".ngc", ".xbx", ".xen", ".n64"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static extension => extension, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public IReadOnlyList<ScriptAssetCandidate> Candidates { get; }

    /// <summary>Retires children before parents and resumes failed cleanup on the next explicit call.</summary>
    /// <remarks>Completed children are not disposed again. Reentrant calls keep the existing no-op behavior;
    /// callers must retain this catalog after a failed attempt and retry it explicitly.</remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // Keep the existing early return for reentrant disposal. A failed attempt reopens explicit retry.
        _disposed = true;
        try
        {
            AssetInputRetirement.RetireOwner(_inputs);
        }
        catch
        {
            _disposed = false;
            throw;
        }
    }

    public static ScriptArchiveCatalog Open(
        string archivePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        cancellationToken.ThrowIfCancellationRequested();

        var root = ArchiveFileSystem.TryOpen(archivePath)
                   ?? throw new InvalidDataException(
                       $"'{Path.GetFileName(archivePath)}' is not a supported enumerable archive.");
        return Open(root, cancellationToken);
    }

    /// <summary>
    ///     Opens an already-created filesystem and assumes ownership of it. This
    ///     overload also provides a fully in-memory seam for focused tests.
    /// </summary>
    internal static ScriptArchiveCatalog Open(
        IArchiveFileSystem root,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        var owned = new List<IArchiveFileSystem> { root };
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = new List<ScriptAssetCandidate>();
            var pending = new Queue<IArchiveFileSystem>();
            pending.Enqueue(root);

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileSystem = pending.Dequeue();
                foreach (var entry in fileSystem.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var kind = ScriptAssetParser.ClassifyEntryName(entry.Name);
                    if (kind is { } scriptKind)
                    {
                        var source = new ScriptArchiveAssetSource(fileSystem, entry);
                        candidates.Add(new ScriptAssetCandidate(
                            source,
                            source.DisplayName,
                            scriptKind));
                    }

                    var nested = fileSystem.TryOpenNested(entry, cancellationToken);
                    if (nested == null)
                    {
                        continue;
                    }

                    owned.Add(nested);
                    pending.Enqueue(nested);
                }
            }

            var ordered = candidates
                .OrderBy(static candidate => candidate.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static candidate => candidate.DisplayName, StringComparer.Ordinal)
                .ToArray();
            return new ScriptArchiveCatalog(owned, ordered);
        }
        catch (Exception failure)
        {
            RetireFailedDiscovery(failure, owned);
            throw;
        }
    }

    /// <summary>Retains failed admission before returned children and parents without replacing the original error.</summary>
    /// <param name="failure">The original discovery or nested-admission failure.</param>
    /// <param name="owned">Archives registered in discovery order before the failure.</param>
    private static void RetireFailedDiscovery(Exception failure, List<IArchiveFileSystem> owned)
        => AssetInputRetirement.RetireFailedAdmission(failure, CreateRetirementResources(owned), nameof(ScriptArchiveCatalog));

    /// <summary>Adapts the original archive instances in reverse discovery order without releasing them.</summary>
    /// <param name="owned">Registered archives whose children must precede their parents.</param>
    /// <returns>Ordered adapters for the existing Shared retry owner.</returns>
    private static IAsyncDisposable[] CreateRetirementResources(List<IArchiveFileSystem> owned)
    {
        var resources = new IAsyncDisposable[owned.Count];
        for (var index = 0; index < owned.Count; index++)
        {
            resources[index] = new ExploreArchiveOwner(owned[owned.Count - index - 1]);
        }
        return resources;
    }
}
