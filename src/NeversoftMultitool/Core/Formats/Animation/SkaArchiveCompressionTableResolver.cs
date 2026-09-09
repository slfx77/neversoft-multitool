using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Animation;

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

    internal static SkaCompressionTableResolution ResolveLocal(ArchiveAssetSource source)
    {
        return Catalogs.GetValue(source.Backend, static backend => new ArchiveTableCatalog(backend))
            .Resolve(GetDirectory(source.Entry.Directory, source.Entry.Name));
    }

    private static string GetDirectory(string directory, string name)
    {
        if (!string.IsNullOrEmpty(directory))
        {
            return directory.Replace('\\', '/').Trim('/');
        }

        var normalized = name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator].Trim('/');
    }

    private sealed class ArchiveTableCatalog
    {
        private static string GetBasename(string name)
        {
            var separator = name.LastIndexOfAny(['/', '\\']);
            return separator < 0 ? name : name[(separator + 1)..];
        }

        private readonly ArchiveAssetBackend _backend;

        private readonly Dictionary<string, Dictionary<string, List<ArchiveEntry>>> _entriesByDirectory =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly Lazy<SkaCompressTable?> _fileSystemFallback;

        private readonly ConcurrentDictionary<string, Lazy<SkaCompressionTableResolution>> _resolutions =
            new(StringComparer.OrdinalIgnoreCase);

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
                {
                    continue;
                }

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

        internal SkaCompressionTableResolution Resolve(string directory)
        {
            return _resolutions.GetOrAdd(
                    directory,
                    key => new Lazy<SkaCompressionTableResolution>(
                        () => ResolveCore(key),
                        LazyThreadSafetyMode.ExecutionAndPublication))
                .Value;
        }

        internal SkaCompressTable? ResolveFileSystemFallback()
        {
            return _fileSystemFallback.Value;
        }

        private SkaCompressionTableResolution ResolveCore(string directory)
        {
            if (!_entriesByDirectory.TryGetValue(directory, out var entriesByName))
            {
                return SkaCompressionTableResolution.Absent;
            }

            (ArchiveEntry Q, ArchiveEntry T)? selected = null;
            var sawTableArtifact = false;
            foreach (var (qName, tName) in TableNames)
            {
                entriesByName.TryGetValue(qName, out var qMatches);
                entriesByName.TryGetValue(tName, out var tMatches);
                var qCount = qMatches?.Count ?? 0;
                var tCount = tMatches?.Count ?? 0;
                if (qCount == 0 && tCount == 0)
                {
                    continue;
                }

                sawTableArtifact = true;
                if (qCount != 1 || tCount != 1 || selected is not null)
                {
                    return SkaCompressionTableResolution.InvalidOrAmbiguous;
                }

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
}
