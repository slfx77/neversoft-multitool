using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats;

/// <summary>
///     Shared access to an archive's entry table plus per-entry byte reads.
///     One instance per archive (or nested archive); created once by a tab's
///     scanner and referenced by every <see cref="ArchiveAssetSource" /> it
///     produces. A thin compatibility shim over <see cref="IArchiveFileSystem" />
///     — reads are handle-based and thread-safe, with no whole-file buffering,
///     so archives beyond 2 GB open fine.
/// </summary>
public sealed class ArchiveAssetBackend
{
    // The historical tab-enumerable set. DDX/BON/ZIP/CUT open via
    // ArchiveFileSystem directly when a consumer opts in.
    private static readonly ArchiveAssetType[] LegacyEnumerableTypes =
    [
        ArchiveAssetType.Wad, ArchiveAssetType.Pre, ArchiveAssetType.CompressedPre,
        ArchiveAssetType.Pkr, ArchiveAssetType.Pak, ArchiveAssetType.N64, ArchiveAssetType.Nds,
        ArchiveAssetType.Gob, ArchiveAssetType.Sdat, ArchiveAssetType.Gba,
        ArchiveAssetType.Jar, ArchiveAssetType.J2meResource, ArchiveAssetType.Zodiac, ArchiveAssetType.Jamdat,
        ArchiveAssetType.Dtrz
    ];

    private ArchiveAssetBackend(IArchiveFileSystem fileSystem)
    {
        FileSystem = fileSystem;
    }

    /// <summary>The underlying filesystem, for consumers that need nested opens or path lookups.</summary>
    public IArchiveFileSystem FileSystem { get; }

    /// <summary>Real disk path of the outermost container file.</summary>
    public string ArchivePath => FileSystem.ContainerPath;

    /// <summary>"SKATE3.WAD" for roots, "SKATE3.WAD::pre/Ap.pre" for nested archives.</summary>
    public string DisplayPath => FileSystem.DisplayPath;

    public ArchiveAssetType Type => FileSystem.Type;
    public IReadOnlyList<ArchiveEntry> Entries => FileSystem.Entries;

    /// <summary>
    ///     Probes <paramref name="path" /> and returns a backend if it's a supported
    ///     archive, or null otherwise. PAK archives that look like THAW worldzones
    ///     are filtered by the callers' scan gates — they go through the dedicated
    ///     worldzone pipeline instead of per-entry enumeration.
    /// </summary>
    public static ArchiveAssetBackend? TryOpen(string path)
    {
        return TryOpenCore(path, false);
    }

    /// <summary>Wraps an existing filesystem only when its type belongs to the legacy enumerable archive set.</summary>
    /// <param name="fileSystem">The filesystem retained by its existing owner; this method never disposes it.</param>
    /// <returns>A borrowed backend over the same entry objects, or null without closing an unsupported filesystem.</returns>
    /// <exception cref="ArgumentNullException">The filesystem is null.</exception>
    /// <remarks>The caller must retain the actual source lease throughout enumeration and every dependent read.</remarks>
    internal static ArchiveAssetBackend? TryBorrowLegacy(IArchiveFileSystem fileSystem)
    {
        return TryBorrow(fileSystem, includeCut: false, includeZip: false);
    }

    /// <summary>Wraps an existing archive while allowing independently selected CUT and ZIP domains.</summary>
    /// <param name="fileSystem">The original filesystem and entry table retained by the source owner.</param>
    /// <param name="includeCut">Allows CUT after the caller has applied its physical-container gate.</param>
    /// <param name="includeZip">Allows ZIP without broadening other native archive domains.</param>
    /// <returns>A borrowed backend, or null without closing an excluded filesystem.</returns>
    /// <exception cref="ArgumentNullException">The filesystem is null.</exception>
    internal static ArchiveAssetBackend? TryBorrow(IArchiveFileSystem fileSystem, bool includeCut, bool includeZip)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        return LegacyEnumerableTypes.Contains(fileSystem.Type)
            || includeCut && fileSystem.Type == ArchiveAssetType.Cut
            || includeZip && fileSystem.Type == ArchiveAssetType.Zip
            ? new ArchiveAssetBackend(fileSystem)
            : null;
    }

    /// <summary>
    ///     Opens the ordinary tab-enumerable archive set plus CUT containers.
    ///     CUT is opt-in because most tabs intentionally treat cutscene members
    ///     as one higher-level asset; mesh scanning needs their exact local
    ///     skin/skeleton ownership table.
    /// </summary>
    public static ArchiveAssetBackend? TryOpenIncludingCut(string path)
    {
        return TryOpenCore(path, true);
    }

    /// <summary>Opens the normal enumerable set plus ZIP entries for explicit Explore mesh and map browsing.</summary>
    /// <param name="path">The physical archive path; ZIP supports existing STORE/DEFLATE local headers without data descriptors.</param>
    /// <returns>A backend owning its opened filesystem, or null for malformed or unsupported archives.</returns>
    public static ArchiveAssetBackend? TryOpenIncludingZip(string path)
    {
        return TryOpenCore(path, includeCut: false, includeZip: true);
    }

    /// <summary>Closes filesystems outside the requested native archive domains before returning null.</summary>
    /// <param name="path">The physical archive to probe using the existing readers.</param>
    /// <param name="includeCut">Allows CUT only for callers that perform their physical-container gate.</param>
    /// <param name="includeZip">Allows the existing local-header ZIP reader without enabling DDX or BON.</param>
    /// <returns>The opened backend when its type is allowed and its reader accepts the input.</returns>
    private static ArchiveAssetBackend? TryOpenCore(string path, bool includeCut, bool includeZip = false)
    {
        var fs = ArchiveFileSystem.TryOpen(path);
        if (fs == null)
        {
            return null;
        }

        var backend = TryBorrow(fs, includeCut, includeZip);
        if (backend is null)
        {
            fs.Dispose();
        }
        return backend;
    }

    /// <summary>
    ///     Decompressed/raw bytes of one entry from the archive. Thread-safe.
    /// </summary>
    public byte[] ReadEntryBytes(ArchiveEntry entry)
    {
        return FileSystem.ReadEntry(entry);
    }

    /// <summary>
    ///     Locate an entry by basename (case-insensitive). Directory prefixes are
    ///     ignored — companion lookups treat the archive as a flat namespace.
    /// </summary>
    public ArchiveEntry? FindEntry(string basename)
    {
        var matches = FindAllByName(basename);
        return matches.Count > 0 ? matches[0] : null;
    }

    /// <summary>Full relative-path lookup; case-insensitive; '\' and '/' both accepted.</summary>
    public ArchiveEntry? FindByPath(string relativePath)
    {
        return FileSystem.FindByPath(relativePath);
    }

    /// <summary>All entries sharing a basename — lets locators disambiguate by directory.</summary>
    public IReadOnlyList<ArchiveEntry> FindAllByName(string basename)
    {
        // Plaintext HED/WAD tables may store the full relative path in Name
        // rather than splitting it into Directory + Name. Preserve archive
        // order and honor this API's basename contract even when a table mixes
        // root names with path-bearing names.
        return Entries
            .Where(entry => string.Equals(
                EntryBasename(entry.Name), basename, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        static string EntryBasename(string value)
        {
            var separator = value.LastIndexOfAny(['/', '\\']);
            return separator >= 0 ? value[(separator + 1)..] : value;
        }
    }

    /// <summary>
    ///     Opens a nested archive entry (.pre/.prx/.pkr/.pak inside a WAD/PRE) as a
    ///     child backend, or null when the entry is not a parseable nested archive.
    /// </summary>
    public ArchiveAssetBackend? TryOpenNested(ArchiveEntry entry)
        => TryOpenNested(entry, CancellationToken.None);

    /// <summary>Opens a nested backend with cancellation during supported bounded admission.</summary>
    /// <param name="entry">The exact original nested archive occurrence.</param>
    /// <param name="cancellationToken">Cancels admission, not the returned backend's lifetime.</param>
    /// <returns>The caller-owned child backend, or null for an unsupported or malformed entry.</returns>
    /// <exception cref="OperationCanceledException">Admission was canceled.</exception>
    public ArchiveAssetBackend? TryOpenNested(ArchiveEntry entry, CancellationToken cancellationToken)
    {
        var child = FileSystem.TryOpenNested(entry, cancellationToken);
        return child == null ? null : new ArchiveAssetBackend(child);
    }
}
