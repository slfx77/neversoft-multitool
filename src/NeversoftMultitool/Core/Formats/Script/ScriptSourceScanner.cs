using System.Collections.ObjectModel;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Discovers original script inputs through the retained Explore source without buffering their payloads.</summary>
/// <remarks>The caller completes metadata parsing before calling CompleteScan and publishing these inputs.</remarks>
internal static class ScriptSourceScanner
{
    /// <summary>Identifies one selected loose script without enumerating or reading sibling files.</summary>
    /// <param name="path">The selected file directly within the retained folder.</param>
    /// <param name="lifetime">The exact window folder owner acquired before parsing.</param>
    /// <param name="cancellationToken">Cancels selection before opening the file.</param>
    /// <returns>The original file input and source-qualified relative identity.</returns>
    /// <exception cref="ArgumentException">The file's parent differs from the retained folder.</exception>
    /// <exception cref="InvalidDataException">The selected file has no supported script suffix.</exception>
    internal static ScriptScanAsset ScanFile(string path, ExploreSourceLifetime lifetime,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        var fullPath = Path.GetFullPath(path);
        lifetime.ValidateScanSource(Path.GetDirectoryName(fullPath)!, directory: true);
        cancellationToken.ThrowIfCancellationRequested();
        var name = Path.GetFileName(fullPath);
        var kind = ScriptAssetParser.ClassifyEntryName(name);
        if (kind is null && !ScriptAssetParser.IsGbcFileName(name))
        {
            throw new InvalidDataException($"'{name}' does not have a supported script suffix.");
        }
        var source = new FileSystemAssetSource(fullPath);
        var length = CaptureFileLength(fullPath);
        var scriptKind = kind ?? ProbeGbcCartridge(source, length, cancellationToken)
            ?? throw new InvalidDataException($"'{name}' is not a recognized THPS1 or THPS2 Game Boy Color cartridge.");
        return new ScriptScanAsset(source, scriptKind,
            new AssetReference(lifetime.Snapshot.Source.Id, name), name) { ByteLength = length };
    }

    /// <summary>Finds loose scripts recursively while preserving their original source-relative identity.</summary>
    /// <param name="inputDirectory">The exact directory retained by the Explore lifetime.</param>
    /// <param name="lifetime">The source owner acquired before scanning starts.</param>
    /// <param name="cancellationToken">Cancels discovery; source replacement also cancels this scan.</param>
    /// <returns>Immutable script candidates ordered by leaf name, then ordinal full path.</returns>
    internal static IReadOnlyList<ScriptScanAsset> ScanDirectory(string inputDirectory,
        ExploreSourceLifetime lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        lifetime.ValidateScanSource(inputDirectory, directory: true);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, lifetime.Snapshot.CancellationToken);
        var token = cancellation.Token;
        token.ThrowIfCancellationRequested();
        List<ScriptScanAsset> assets = [];
        foreach (var path in Directory.EnumerateFiles(inputDirectory, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            var kind = ScriptAssetParser.ClassifyEntryName(path);
            var isCartridge = kind is null && ScriptAssetParser.IsGbcFileName(path);
            if (kind is null && !isCartridge)
            {
                continue;
            }
            var source = new FileSystemAssetSource(path);
            var length = CaptureFileLength(path);
            if (isCartridge)
            {
                kind = ProbeGbcCartridge(source, length, token);
            }
            if (kind is not { } scriptKind)
            {
                continue;
            }
            var relativePath = Path.GetRelativePath(inputDirectory, path);
            assets.Add(new ScriptScanAsset(source, scriptKind,
                new AssetReference(lifetime.Snapshot.Source.Id, relativePath), relativePath) { ByteLength = length });
        }
        token.ThrowIfCancellationRequested();
        return Array.AsReadOnly(assets.OrderBy(static asset => asset.Source.EntryName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static asset => asset.DisplayName, StringComparer.Ordinal).ToArray());
    }

    // The bounded header probe identifies candidates. The parser verifies the whole retail ROM once.
    private static ScriptAssetKind? ProbeGbcCartridge(AssetSource source, long? length, CancellationToken token)
    {
        const int thps1Length = 1_048_576;
        if (length is not (thps1Length or GbcThps2FrameProgramCatalog.RomBytes))
        {
            return null;
        }
        try
        {
            using var stream = source.OpenRead(token);
            Span<byte> header = stackalloc byte[0x149];
            stream.ReadExactly(header);
            token.ThrowIfCancellationRequested();
            if (header[0x143] != 0xC0)
            {
                return null;
            }
            var gameCode = header.Slice(0x13F, 4);
            return length switch
            {
                thps1Length when gameCode.SequenceEqual("BTFE"u8) && header[0x148] == 5 => ScriptAssetKind.GbcThps1,
                GbcThps2FrameProgramCatalog.RomBytes when gameCode.SequenceEqual("BTGE"u8) && header[0x148] == 6 =>
                    ScriptAssetKind.GbcThps2,
                _ => null
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Traverses all supported archive families breadth first using each captured original entry table.</summary>
    /// <param name="archivePath">The exact physical source retained by the Explore lifetime.</param>
    /// <param name="lifetime">Owns the original source and every child opened during discovery.</param>
    /// <param name="cancellationToken">Cancels entry discovery and nested archive opening.</param>
    /// <returns>Ordered original script inputs, including separately identified duplicate and nested occurrences.</returns>
    /// <exception cref="InvalidDataException">The root input has no supported enumerable archive.</exception>
    /// <remarks>Each original entry is offered to TryOpenNested, preserving the catalog's existing format coverage and nesting cap.</remarks>
    internal static IReadOnlyList<ScriptScanAsset> ScanArchive(string archivePath,
        ExploreSourceLifetime lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        lifetime.ValidateScanSource(archivePath, directory: false);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, lifetime.Snapshot.CancellationToken);
        var token = cancellation.Token;
        token.ThrowIfCancellationRequested();
        var fileSystem = lifetime.BorrowFileSystem()
            ?? throw new InvalidDataException(
                $"'{Path.GetFileName(archivePath)}' is not a supported enumerable archive.");
        var root = (ExploreArchiveSource)lifetime.Snapshot.Source;
        var archiveName = Path.GetFileName(archivePath);
        List<ScriptScanAsset> assets = [];
        var pending = new Queue<ScriptPendingArchive>();
        pending.Enqueue(new ScriptPendingArchive(fileSystem, string.Empty, string.Empty));
        while (pending.TryDequeue(out var current))
        {
            token.ThrowIfCancellationRequested();
            var index = lifetime.GetEntryIndex(current.FileSystem);
            for (var ordinal = 0; ordinal < index.Count; ordinal++)
            {
                token.ThrowIfCancellationRequested();
                var entry = index.GetEntry(ordinal);
                var rootReference = current.Occurrence.Length == 0
                    ? root.GetReference(current.FileSystem, entry) : null;
                var occurrence = rootReference?.OccurrenceId
                    ?? current.Occurrence + "/" + ordinal.ToString("x8", CultureInfo.InvariantCulture);
                var path = current.Path.Length == 0 ? entry.FullName : current.Path + "::" + entry.FullName;
                var kind = ScriptAssetParser.ClassifyEntryName(entry.Name);
                ScriptArchiveAssetSource? source = null;
                if (kind is null && current.FileSystem.Type == ArchiveAssetType.Zip &&
                    entry.CompressedSize <= int.MaxValue && ScriptAssetParser.IsGbcFileName(entry.Name))
                {
                    source = new ScriptArchiveAssetSource(current.FileSystem, entry);
                    kind = ProbeGbcCartridge(source, entry.Size, token);
                }

                if (kind is { } scriptKind)
                {
                    source ??= new ScriptArchiveAssetSource(current.FileSystem, entry);
                    var reference = rootReference ?? new AssetReference(root.Id, path,
                        "nmt-script-nested-v1:" + occurrence);
                    assets.Add(new ScriptScanAsset(source, scriptKind, reference, archiveName + "::" + path)
                        { ByteLength = entry.Size >= 0 ? entry.Size : null });
                }

                var child = lifetime.OpenNested(current.FileSystem, entry, token);
                if (child is not null)
                {
                    pending.Enqueue(new ScriptPendingArchive(child, path, occurrence));
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return Order(assets);
    }

    /// <summary>Captures loose-file extent without changing discovery's existing deferred payload-error boundary.</summary>
    /// <param name="path">The original selected or enumerated loose path.</param>
    /// <returns>The metadata length, or unknown when the file disappeared or metadata access was denied.</returns>
    private static long? CaptureFileLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Preserves the script catalog's stable case-insensitive then ordinal display sorting.</summary>
    /// <param name="assets">Candidates in original breadth-first discovery order.</param>
    /// <returns>A read-only ordered collection whose equal display names retain their original occurrence order.</returns>
    private static ReadOnlyCollection<ScriptScanAsset> Order(List<ScriptScanAsset> assets)
        => Array.AsReadOnly(assets.OrderBy(static asset => asset.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static asset => asset.DisplayName, StringComparer.Ordinal).ToArray());
}
