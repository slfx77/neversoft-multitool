using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>
///     Q48/T48 compression lookup tables (256 entries each).
///     Loaded from external files, shared across all animations.
/// </summary>
internal sealed class SkaCompressTable
{
    public required SkaCompressEntry[] Q48 { get; init; }
    public required SkaCompressEntry[] T48 { get; init; }

    /// <summary>
    ///     Load Q48/T48 tables from raw binary files.
    ///     Each file is 2048 bytes (256 entries × 8 bytes: x48(s16) + y48(s16) + z48(s16) + n8(s16)).
    /// </summary>
    internal static SkaCompressTable? TryLoad(string q48Path, string t48Path)
    {
        if (!File.Exists(q48Path) || !File.Exists(t48Path))
            return null;

        return TryLoad(File.ReadAllBytes(q48Path), File.ReadAllBytes(t48Path));
    }

    internal static SkaCompressTable? TryLoad(
        ReadOnlySpan<byte> q48Data,
        ReadOnlySpan<byte> t48Data)
    {

        if (q48Data.Length != 2048 || t48Data.Length != 2048)
            return null;

        return new SkaCompressTable
        {
            Q48 = ParseEntries(q48Data),
            T48 = ParseEntries(t48Data)
        };
    }

    private static SkaCompressEntry[] ParseEntries(ReadOnlySpan<byte> data)
    {
        var entries = new SkaCompressEntry[256];
        for (var i = 0; i < 256; i++)
        {
            var off = i * 8;
            entries[i] = new SkaCompressEntry(
                BinaryPrimitives.ReadInt16LittleEndian(data[off..]),
                BinaryPrimitives.ReadInt16LittleEndian(data[(off + 2)..]),
                BinaryPrimitives.ReadInt16LittleEndian(data[(off + 4)..]),
                BinaryPrimitives.ReadInt16LittleEndian(data[(off + 6)..]));
        }

        return entries;
    }
}

internal enum SkaCompressionTableResolutionKind
{
    Absent,
    Found,
    InvalidOrAmbiguous
}

internal readonly record struct SkaCompressionTableResolution(
    SkaCompressionTableResolutionKind Kind,
    SkaCompressTable? Table)
{
    internal static SkaCompressionTableResolution Absent =>
        new(SkaCompressionTableResolutionKind.Absent, null);

    internal static SkaCompressionTableResolution InvalidOrAmbiguous =>
        new(SkaCompressionTableResolutionKind.InvalidOrAmbiguous, null);

    internal static SkaCompressionTableResolution Found(SkaCompressTable table) =>
        new(SkaCompressionTableResolutionKind.Found, table);
}

/// <summary>
///     Resolves a compressed SKA's lookup tables. An exact pair in the entry's
///     own archive directory owns the clip. When that directory has no table
///     artifacts at all, the outer archive's filesystem path may locate the
///     build-level data/anims pair used by shipped THAW Xen archives. A partial,
///     malformed, duplicate, or multi-pair local owner always fails closed and
///     is never hidden by the filesystem fallback.
/// </summary>
internal static class SkaArchiveCompressionTableResolver
{
    private static readonly (string Q, string T)[] TableNames =
    [
        ("standardkeyQ.bin", "standardkeyT.bin"),
        ("standardkeyQ.bin.ps3", "standardkeyT.bin.ps3"),
        ("standardkeyQ.bin.xen", "standardkeyT.bin.xen")
    ];

    private static readonly ConditionalWeakTable<ArchiveAssetBackend, ArchiveTableCatalog> Catalogs = new();

    internal static SkaCompressTable? TryResolve(ArchiveAssetSource source)
    {
        var catalog = Catalogs.GetValue(
            source.Backend,
            static backend => new ArchiveTableCatalog(backend));
        var local = catalog.Resolve(GetDirectory(source.Entry.Directory, source.Entry.Name));
        return local.Kind switch
        {
            SkaCompressionTableResolutionKind.Found => local.Table,
            SkaCompressionTableResolutionKind.Absent =>
                catalog.ResolveFileSystemFallback(),
            _ => null
        };
    }

    internal static SkaCompressionTableResolution ResolveLocal(ArchiveAssetSource source) =>
        Catalogs.GetValue(source.Backend, static backend => new ArchiveTableCatalog(backend))
            .Resolve(GetDirectory(source.Entry.Directory, source.Entry.Name));

    private sealed class ArchiveTableCatalog
    {
        private readonly ArchiveAssetBackend _backend;
        private readonly Dictionary<string, Dictionary<string, List<ArchiveEntry>>> _entriesByDirectory =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Lazy<SkaCompressionTableResolution>> _resolutions =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Lazy<SkaCompressTable?> _fileSystemFallback;

        internal ArchiveTableCatalog(ArchiveAssetBackend backend)
        {
            _backend = backend;
            _fileSystemFallback = new Lazy<SkaCompressTable?>(
                () => SkaFileSystemCompressionTableResolver.TryResolve(backend.ArchivePath),
                LazyThreadSafetyMode.ExecutionAndPublication);
            var tableBasenames = TableNames
                .SelectMany(static names => new[] { names.Q, names.T })
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Build this once per backend. Large animation archives can contain
            // hundreds of clips; rescanning every archive entry for every clip
            // turns discovery into quadratic work.
            foreach (var entry in backend.Entries)
            {
                var basename = GetBasename(entry.Name);
                if (!tableBasenames.Contains(basename))
                    continue;

                var directory = GetDirectory(entry.Directory, entry.Name);
                if (!_entriesByDirectory.TryGetValue(directory, out var entriesByName))
                {
                    entriesByName = new Dictionary<string, List<ArchiveEntry>>(
                        StringComparer.OrdinalIgnoreCase);
                    _entriesByDirectory.Add(directory, entriesByName);
                }

                if (!entriesByName.TryGetValue(basename, out var entries))
                {
                    entries = [];
                    entriesByName.Add(basename, entries);
                }

                entries.Add(entry);
            }
        }

        internal SkaCompressionTableResolution Resolve(string directory) =>
            _resolutions.GetOrAdd(
                    directory,
                    key => new Lazy<SkaCompressionTableResolution>(
                        () => ResolveCore(key),
                        LazyThreadSafetyMode.ExecutionAndPublication))
                .Value;

        internal SkaCompressTable? ResolveFileSystemFallback() =>
            _fileSystemFallback.Value;

        private SkaCompressionTableResolution ResolveCore(string directory)
        {
            if (!_entriesByDirectory.TryGetValue(directory, out var entriesByName))
                return SkaCompressionTableResolution.Absent;

            (ArchiveEntry Q, ArchiveEntry T)? selected = null;
            var sawTableArtifact = false;
            foreach (var (qName, tName) in TableNames)
            {
                entriesByName.TryGetValue(qName, out var qMatches);
                entriesByName.TryGetValue(tName, out var tMatches);
                var qCount = qMatches?.Count ?? 0;
                var tCount = tMatches?.Count ?? 0;
                if (qCount == 0 && tCount == 0)
                    continue;

                sawTableArtifact = true;
                if (qCount != 1 || tCount != 1 || selected is not null)
                    return SkaCompressionTableResolution.InvalidOrAmbiguous;

                selected = (qMatches![0], tMatches![0]);
            }

            if (selected is not { } pair)
            {
                return sawTableArtifact
                    ? SkaCompressionTableResolution.InvalidOrAmbiguous
                    : SkaCompressionTableResolution.Absent;
            }

            try
            {
                var table = SkaCompressTable.TryLoad(
                    _backend.ReadEntryBytes(pair.Q),
                    _backend.ReadEntryBytes(pair.T));
                return table == null
                    ? SkaCompressionTableResolution.InvalidOrAmbiguous
                    : SkaCompressionTableResolution.Found(table);
            }
            catch
            {
                return SkaCompressionTableResolution.InvalidOrAmbiguous;
            }
        }
    }

    private static string GetDirectory(string directory, string name)
    {
        if (!string.IsNullOrEmpty(directory))
            return directory.Replace('\\', '/').Trim('/');

        var normalized = name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator].Trim('/');
    }

    private static string GetBasename(string name)
    {
        var separator = name.LastIndexOfAny(['/', '\\']);
        return separator < 0 ? name : name[(separator + 1)..];
    }
}

/// <summary>
///     Finds the build-level Q48/T48 pair for a filesystem asset or an outer
///     archive path. Every lookup revalidates and reloads the tiny 4 KiB pair;
///     absent, ambiguous, malformed, transient-I/O, and same-metadata replacement
///     results therefore cannot poison the process lifetime. Archive callers put
///     one successful result behind their per-backend immutable snapshot.
/// </summary>
internal static class SkaFileSystemCompressionTableResolver
{
    private static readonly (string Q, string T)[] TableNames =
    [
        ("standardkeyQ.bin", "standardkeyT.bin"),
        ("standardkeyQ.bin.ps3", "standardkeyT.bin.ps3"),
        ("standardkeyQ.bin.xen", "standardkeyT.bin.xen")
    ];

    private static readonly string[] TableDirectories =
    [
        "BIN", "bin", "anims", "Bits/anims", "bits/anims", "pre/anims", "pre/Bits/anims",
        "pre/bits/anims", "data/anims", "DATA/ANIMS"
    ];

    internal static SkaCompressTable? TryResolve(string assetOrContainerPath)
    {
        var fullPath = Path.GetFullPath(assetOrContainerPath);
        string? startDirectory;
        try
        {
            startDirectory = (File.GetAttributes(fullPath) & FileAttributes.Directory) != 0
                ? fullPath
                : Path.GetDirectoryName(fullPath);
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException
                                           or FileNotFoundException)
        {
            // A caller commonly supplies a prospective archive/asset path. Its
            // containing build can still own the tables before that file exists.
            startDirectory = Path.GetDirectoryName(fullPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Do not turn an inaccessible exact starting point into an ancestor
            // lookup that could silently borrow another build's pair.
            return null;
        }
        if (string.IsNullOrEmpty(startDirectory))
            return null;

        var resolution = ResolveCore(startDirectory);
        return resolution.Kind == SkaCompressionTableResolutionKind.Found
            ? resolution.Table
            : null;
    }

    private static SkaCompressionTableResolution ResolveCore(string startDirectory)
    {
        for (var directory = startDirectory;
             !string.IsNullOrEmpty(directory);
             directory = Path.GetDirectoryName(directory))
        {
            foreach (var relativeDirectory in TableDirectories)
            {
                var candidateDirectory = Path.Combine(directory, relativeDirectory);
                var resolution = ResolveExactDirectory(candidateDirectory);
                if (resolution.Kind != SkaCompressionTableResolutionKind.Absent)
                    return resolution;
            }
        }

        return SkaCompressionTableResolution.Absent;
    }

    private static SkaCompressionTableResolution ResolveExactDirectory(string directory)
    {
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.Directory) == 0)
                return SkaCompressionTableResolution.Absent;
        }
        catch (Exception exception) when (exception is DirectoryNotFoundException
                                           or FileNotFoundException)
        {
            return SkaCompressionTableResolution.Absent;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Directory.Exists intentionally hides access failures as false.
            // Preserve the distinction so an inaccessible nearer owner cannot
            // be mistaken for absence and fall through to an ancestor table.
            return SkaCompressionTableResolution.InvalidOrAmbiguous;
        }

        Dictionary<string, List<string>> pathsByName;
        try
        {
            pathsByName = Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                .GroupBy(static path => Path.GetFileName(path)!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    static group => group.Key,
                    static group => group.ToList(),
                    StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The directory exists and therefore owns this search position. An
            // unreadable owner must stop ancestor fallback rather than silently
            // borrowing a potentially unrelated table from farther up the tree.
            return SkaCompressionTableResolution.InvalidOrAmbiguous;
        }

        (string Q, string T)? selected = null;
        var sawTableArtifact = false;
        foreach (var (qName, tName) in TableNames)
        {
            pathsByName.TryGetValue(qName, out var qMatches);
            pathsByName.TryGetValue(tName, out var tMatches);
            var qCount = qMatches?.Count ?? 0;
            var tCount = tMatches?.Count ?? 0;
            if (qCount == 0 && tCount == 0)
                continue;

            sawTableArtifact = true;
            if (qCount != 1 || tCount != 1 || selected is not null)
                return SkaCompressionTableResolution.InvalidOrAmbiguous;

            selected = (qMatches![0], tMatches![0]);
        }

        if (selected is not { } pair)
        {
            return sawTableArtifact
                ? SkaCompressionTableResolution.InvalidOrAmbiguous
                : SkaCompressionTableResolution.Absent;
        }

        try
        {
            var identity = TableFileIdentity.Capture(pair.Q, pair.T);
            var table = LoadUnchangedPair(identity);
            return table == null
                ? SkaCompressionTableResolution.InvalidOrAmbiguous
                : SkaCompressionTableResolution.Found(table);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return SkaCompressionTableResolution.InvalidOrAmbiguous;
        }
    }

    private static SkaCompressTable? LoadUnchangedPair(TableFileIdentity identity)
    {
        try
        {
            var table = SkaCompressTable.TryLoad(identity.QPath, identity.TPath);
            return table != null && identity.MatchesCurrentFiles() ? table : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private readonly record struct TableFileIdentity(
        string QPath,
        long QLength,
        long QLastWriteUtcTicks,
        string TPath,
        long TLength,
        long TLastWriteUtcTicks)
    {
        internal static TableFileIdentity Capture(string qPath, string tPath)
        {
            var q = Snapshot(qPath);
            var t = Snapshot(tPath);
            return new TableFileIdentity(
                q.Path, q.Length, q.LastWriteUtcTicks,
                t.Path, t.Length, t.LastWriteUtcTicks);
        }

        internal bool MatchesCurrentFiles()
        {
            var q = Snapshot(QPath);
            var t = Snapshot(TPath);
            return q.Length == QLength
                   && q.LastWriteUtcTicks == QLastWriteUtcTicks
                   && t.Length == TLength
                   && t.LastWriteUtcTicks == TLastWriteUtcTicks;
        }

        private static FileSnapshot Snapshot(string path)
        {
            var fullPath = Path.GetFullPath(path);
            var info = new FileInfo(fullPath);
            info.Refresh();
            if (!info.Exists)
                throw new IOException($"Compression table '{fullPath}' no longer exists.");
            return new FileSnapshot(fullPath, info.Length, info.LastWriteTimeUtc.Ticks);
        }
    }

    private readonly record struct FileSnapshot(
        string Path,
        long Length,
        long LastWriteUtcTicks);
}
