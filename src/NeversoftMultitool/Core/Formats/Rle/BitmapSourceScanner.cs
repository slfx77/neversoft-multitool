using System.Globalization;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Discovers bitmap inputs through the existing Explore owner without reopening its archive.</summary>
/// <remarks>The caller serializes scans, calls CompleteScan after success, and drains all readers before retirement.</remarks>
internal static class BitmapSourceScanner
{
    /// <summary>Scans supported loose files recursively while retaining their source-relative names.</summary>
    /// <param name="inputDirectory">The exact folder retained by the Explore owner.</param>
    /// <param name="lifetime">The source owner acquired before scanning begins.</param>
    /// <param name="cancellationToken">Cancels discovery and width probes.</param>
    /// <returns>Ordered bitmap inputs with source-qualified references.</returns>
    internal static IReadOnlyList<BitmapScanAsset> ScanDirectory(string inputDirectory,
        ExploreSourceLifetime lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        lifetime.ValidateScanSource(inputDirectory, directory: true);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, lifetime.Snapshot.CancellationToken);
        var token = cancellation.Token;
        token.ThrowIfCancellationRequested();
        List<BitmapScanAsset> assets = [];
        foreach (var path in Directory.EnumerateFiles(inputDirectory, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            if (!BitmapFile.IsSupportedExtension(path))
            {
                continue;
            }
            var relativePath = Path.GetRelativePath(inputDirectory, path);
            var source = new FileSystemAssetSource(path);
            assets.Add(new BitmapScanAsset(source, Path.GetFileName(path), relativePath,
                DetectWidth(source, token), new AssetReference(lifetime.Snapshot.Source.Id, relativePath)));
        }
        token.ThrowIfCancellationRequested();
        return Order(assets);
    }

    /// <summary>Scans the borrowed original table and retained nested archives, preserving duplicate occurrences.</summary>
    /// <param name="archivePath">The exact physical archive retained by the Explore owner.</param>
    /// <param name="lifetime">Owns the original source and every nested archive opened by this scan.</param>
    /// <param name="cancellationToken">Cancels discovery, child opening and width probes.</param>
    /// <returns>Ordered bitmap inputs; unsupported root archive families produce no entries.</returns>
    internal static IReadOnlyList<BitmapScanAsset> ScanArchive(string archivePath,
        ExploreSourceLifetime lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        lifetime.ValidateScanSource(archivePath, directory: false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, lifetime.Snapshot.CancellationToken);
        var token = cancellation.Token;
        token.ThrowIfCancellationRequested();
        var backend = lifetime.BorrowArchive();
        if (backend is null)
        {
            return [];
        }
        var root = (ExploreArchiveSource)lifetime.Snapshot.Source;
        var archiveName = Path.GetFileName(archivePath);
        List<BitmapScanAsset> assets = [];
        var pending = new Queue<PendingArchive>();
        pending.Enqueue(new PendingArchive(backend, string.Empty, string.Empty));
        while (pending.TryDequeue(out var current))
        {
            token.ThrowIfCancellationRequested();
            for (var ordinal = 0; ordinal < current.Backend.Entries.Count; ordinal++)
            {
                token.ThrowIfCancellationRequested();
                var entry = current.Backend.Entries[ordinal];
                var source = new ArchiveAssetSource(current.Backend, entry);
                // Root references come from Explore's captured table. Nested identity carries
                // every original ancestor ordinal, so equally named containers cannot alias.
                var rootReference = current.Occurrence.Length == 0 ? root.GetReference(source) : null;
                var occurrence = current.Occurrence.Length == 0
                    ? rootReference!.OccurrenceId!
                    : current.Occurrence + "/" + ordinal.ToString("x8", CultureInfo.InvariantCulture);
                var path = current.Path.Length == 0 ? entry.FullName : current.Path + "::" + entry.FullName;
                if (BitmapFile.IsSupportedExtension(entry.Name))
                {
                    var reference = rootReference ?? new AssetReference(root.Id, path,
                        "nmt-bitmap-nested-v1:" + occurrence);
                    var leafName = Path.GetFileName(entry.Name.Replace('\\', '/'));
                    assets.Add(new BitmapScanAsset(source, leafName, archiveName + "::" + path,
                        DetectWidth(source, token), reference));
                }
                else if (ArchiveTypeDetector.CanNest(entry.Name))
                {
                    var child = lifetime.OpenNested(current.Backend, entry, token);
                    if (child is not null)
                    {
                        pending.Enqueue(new PendingArchive(child, path, occurrence));
                    }
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return Order(assets);
    }

    /// <summary>Keeps malformed or unavailable bitmap entries visible for explicit conversion failure reporting.</summary>
    /// <param name="source">Original source whose lifetime is retained by the caller.</param>
    /// <param name="token">Cancels the probe before and after synchronous legacy decoding.</param>
    /// <returns>The detected width, or zero if the source cannot be inspected.</returns>
    private static int DetectWidth(AssetSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int width;
        try
        {
            width = source.FileSystemPath is { } path && BitmapFile.IsNeversoftExtension(path)
                && !path.EndsWith(".zlb", StringComparison.OrdinalIgnoreCase)
                ? BitmapFile.DetectWidth(path)
                : BitmapFile.DetectWidth(BitmapConversion.ReadBytes(source, token), source.EntryName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                           InvalidDataException or NotSupportedException or ArgumentException)
        {
            width = 0;
        }
        token.ThrowIfCancellationRequested();
        return width;
    }

    /// <summary>Uses original occurrence as the final tie-breaker without changing any displayed path.</summary>
    /// <param name="assets">The completed scan's captured inputs.</param>
    /// <returns>A deterministic presentation order independent of filesystem enumeration.</returns>
    private static BitmapScanAsset[] Order(List<BitmapScanAsset> assets) =>
        [.. assets.OrderBy(static asset => asset.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static asset => asset.RelativePath, StringComparer.Ordinal)
            .ThenBy(static asset => asset.Reference.OccurrenceId, StringComparer.Ordinal)];

    /// <summary>Preserves an opened container's path and original ancestor occurrence chain.</summary>
    /// <param name="Backend">The child backend already registered with the Explore lifetime.</param>
    /// <param name="Path">Source-relative ancestor path, empty only for the root.</param>
    /// <param name="Occurrence">Original ancestor ordinal chain, empty only for the root.</param>
    private sealed record PendingArchive(ArchiveAssetBackend Backend, string Path, string Occurrence);
}
