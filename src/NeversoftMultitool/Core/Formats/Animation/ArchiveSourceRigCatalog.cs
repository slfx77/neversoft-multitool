using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Bounded archive browser shared by the explicit animation- and mesh-rig
///     pickers. Each caller supplies its own exact entry-name policy; the
///     original animation overload deliberately remains narrower than the
///     general skeleton loader.
///     The catalog owns the root backend and every nested backend it opens.
///     Keep it alive through source parsing and validation, then dispose it;
///     parsed rig objects are self-contained.
/// </summary>
internal sealed class ArchiveSourceRigCatalog : IDisposable
{
    private static readonly HashSet<string> EnumerableArchiveExtensions =
    [
        ".wad", ".pre", ".prx", ".prd", ".prf", ".prg",
        ".pkr", ".pak", ".apk"
    ];

    private readonly MediaInputOwner _inputs;
    private bool _disposed;

    /// <summary>Retains original archives for ordered, explicitly retryable disposal.</summary>
    /// <param name="ownedBackends">Archives registered in discovery order.</param>
    /// <param name="candidates">Deferred metadata published by the completed discovery.</param>
    private ArchiveSourceRigCatalog(
        List<ArchiveAssetBackend> ownedBackends,
        IReadOnlyList<ArchiveSourceRigCandidate> candidates)
    {
        _inputs = new MediaInputOwner(CreateRetirementResources(ownedBackends));
        Candidates = candidates;
    }

    /// <summary>
    ///     Final suffixes needed by FileOpenPicker. Platform suffixes expose
    ///     compound containers such as global_s.apk.ngc and scripts.pak.wpc;
    ///     ArchiveTypeDetector/ArchiveAssetBackend still perform strict content
    ///     validation after selection.
    /// </summary>
    public static IReadOnlyList<string> PickerExtensions { get; } =
        ArchiveTypeDetector.ArchiveExtensions
            .Where(EnumerableArchiveExtensions.Contains)
            .Concat([".ps2", ".ngc", ".wpc", ".xbx", ".xen", ".ps3"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static extension => extension, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public IReadOnlyList<ArchiveSourceRigCandidate> Candidates { get; }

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

    /// <summary>
    ///     The animation contract intentionally remains narrower than the
    ///     general skeleton loader: Xbox/WPC mesh-rig selection is a separate
    ///     feature, so .ske.xbx must not appear here merely because the core
    ///     loader can parse it. Content-gated Xbox 360 and PS3 skeletons are
    ///     admitted as explicit animation source rigs only.
    /// </summary>
    public static bool IsCandidateEntryName(string name)
    {
        return name.EndsWith(".ske", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.ngc", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.xen", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ske.ps3", StringComparison.OrdinalIgnoreCase);
    }

    public static ArchiveSourceRigCatalog Open(
        string archivePath,
        CancellationToken cancellationToken = default)
    {
        return Open(archivePath, IsCandidateEntryName, cancellationToken);
    }

    /// <summary>
    ///     Opens the same bounded catalog with a caller-owned exact entry-name
    ///     policy. Ordinary mesh-rig selection admits legacy .ske.xbx without
    ///     inheriting next-generation .ske.xen/.ske.ps3; a strictly proven THAW
    ///     Xbox 360 skin may instead supply its own exact .ske.xen-only policy.
    /// </summary>
    public static ArchiveSourceRigCatalog Open(
        string archivePath,
        Func<string, bool> isCandidateEntryName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(isCandidateEntryName);
        cancellationToken.ThrowIfCancellationRequested();

        var root = ArchiveAssetBackend.TryOpen(archivePath)
                   ?? throw new InvalidDataException(
                       $"'{Path.GetFileName(archivePath)}' is not a supported enumerable archive.");
        return Open(root, isCandidateEntryName, cancellationToken);
    }

    /// <summary>Assumes ownership of an opened root and retains failed nested admission before its parents.</summary>
    /// <param name="root">The owned archive backend, including when discovery is canceled.</param>
    /// <param name="isCandidateEntryName">The caller's unchanged exact candidate-name policy.</param>
    /// <param name="cancellationToken">Cancels discovery and bounded nested admission.</param>
    /// <returns>The same ordered source-rig candidates and their archive owner.</returns>
    internal static ArchiveSourceRigCatalog Open(
        ArchiveAssetBackend root,
        Func<string, bool> isCandidateEntryName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(isCandidateEntryName);
        var owned = new List<ArchiveAssetBackend> { root };

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = new List<ArchiveSourceRigCandidate>();
            var pending = new Queue<ArchiveAssetBackend>();
            pending.Enqueue(root);

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var backend = pending.Dequeue();
                foreach (var entry in backend.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (isCandidateEntryName(entry.Name))
                    {
                        var source = new ArchiveAssetSource(backend, entry);
                        candidates.Add(new ArchiveSourceRigCandidate(source, source.DisplayName));
                    }

                    var nested = backend.TryOpenNested(entry, cancellationToken);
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
            return new ArchiveSourceRigCatalog(owned, ordered);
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
    private static void RetireFailedDiscovery(Exception failure, List<ArchiveAssetBackend> owned)
        => AssetInputRetirement.RetireFailedAdmission(failure, CreateRetirementResources(owned), nameof(ArchiveSourceRigCatalog));

    /// <summary>Adapts the original archive instances in reverse discovery order without releasing them.</summary>
    /// <param name="owned">Registered archives whose children must precede their parents.</param>
    /// <returns>Ordered adapters for the existing Shared retry owner.</returns>
    private static IAsyncDisposable[] CreateRetirementResources(List<ArchiveAssetBackend> owned)
    {
        var resources = new IAsyncDisposable[owned.Count];
        for (var index = 0; index < owned.Count; index++)
        {
            resources[index] = new ExploreArchiveOwner(owned[owned.Count - index - 1].FileSystem);
        }
        return resources;
    }
}
