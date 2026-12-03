using System.Collections.Concurrent;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool;

/// <summary>
///     Off-thread discovery for the Texture tab. Folder scans probe candidate
///     files in parallel (the old UI-thread loop froze for minutes on 10k+
///     texture trees); archive scans enumerate entries INCLUDING nested
///     archives, so level textures that ship inside .pre entries of a WAD are
///     browsable. Returns plain lists — the caller bulk-adds on the UI thread.
/// </summary>
internal static class TextureTabFileScanner
{
    public static ScanResult ScanDirectory(string inputDir, ExploreSourceLifetime lifetime,
        IProgress<int>? progress, CancellationToken ct)
    {
        lifetime.ValidateScanSource(inputDir, directory: true);
        ct.ThrowIfCancellationRequested();
        var candidates = new List<string>();
        var cartridges = new List<string>();
        foreach (var path in Directory.EnumerateFiles(inputDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (OrdinalFileName.HasSuffix(path, ".nds"))
            {
                cartridges.Add(path);
            }
            else if (TextureTabTextureOperations.IsTextureFile(path))
            {
                candidates.Add(path);
            }
        }

        var supported = new ConcurrentBag<PsxFileEntry>();
        var unsupported = new ConcurrentBag<ScanSummaryDialog.UnsupportedFile>();
        var processed = 0;

        Parallel.ForEach(
            candidates,
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount },
            file =>
            {
                FormatProbe.FormatProbeResult probe;
                try { probe = FormatProbeTexture.Probe(file, ct); }
                catch (OperationCanceledException error) when (TextureSourceDecoding.GetInputRetirement(error) is not null)
                {
                    // Parallel cancellation normalization must retain the original cursor/snapshot failure.
                    throw new AggregateException("Texture scan input cleanup failed.", error);
                }
                if (probe.Support == FormatProbe.FormatSupport.Unsupported)
                {
                    unsupported.Add(new ScanSummaryDialog.UnsupportedFile(
                        Path.GetFileName(file), probe.UnsupportedReason ?? "Unknown format"));
                }
                else
                {
                    var fileName = Path.GetFileName(file);
                    supported.Add(new PsxFileEntry
                    {
                        FileName = fileName,
                        Source = new FileSystemAssetSource(file),
                        RelativePath = MakeRelativePath(file, inputDir),
                        Format = TextureTabTextureOperations.ClassifyFormat(fileName)
                    });
                }

                if (progress != null)
                {
                    progress.Report(Interlocked.Increment(ref processed));
                }
            });

        var result = new ScanResult([.. supported], [.. unsupported]);
        foreach (var path in cartridges)
        {
            if (lifetime.OpenFolderArchive(path, ct, ".nds", ArchiveAssetType.Nds) is { } cartridge)
            {
                var parentDirectory = Path.GetDirectoryName(Path.GetRelativePath(inputDir, path));
                AddArchiveEntries(cartridge, lifetime, result, parentDirectory, progress, ct);
            }
        }

        return Sort(result);
    }

    public static ScanResult ScanArchive(string archivePath, ExploreSourceLifetime lifetime,
        IProgress<int>? progress, CancellationToken ct)
    {
        lifetime.ValidateScanSource(archivePath, directory: false);
        ct.ThrowIfCancellationRequested();
        // A cartridge has no filesystem, but the Texture tab's file picker can
        // open its source-bound image catalog directly.
        if (OrdinalFileName.HasSuffix(archivePath, ".gbc"))
        {
            var probe = FormatProbeTexture.Probe(archivePath, ct);
            progress?.Report(1);
            return probe.Support == FormatProbe.FormatSupport.Unsupported
                ? new ScanResult([], [
                    new ScanSummaryDialog.UnsupportedFile(Path.GetFileName(archivePath),
                        probe.UnsupportedReason ?? "Unsupported GBC image source")
                ])
                : new ScanResult([
                    new PsxFileEntry
                    {
                        FileName = Path.GetFileName(archivePath), RelativePath = Path.GetFileName(archivePath),
                        Source = new FileSystemAssetSource(archivePath), Format = TextureFileFormat.GbcImages
                    }
                ], []);
        }

        var backend = lifetime.BorrowArchive(includeCut: false, includeZip: true);
        if (backend == null)
        {
            return new ScanResult([], []);
        }

        var result = new ScanResult([], []);
        AddArchiveEntries(backend, lifetime, result, null, progress, ct);
        return Sort(result);
    }

    private static void AddArchiveEntries(ArchiveAssetBackend backend, ExploreSourceLifetime lifetime,
        ScanResult result, string? parentDirectory, IProgress<int>? progress, CancellationToken ct)
    {
        // Breadth-first over nested archives: THPS3 level .tex dictionaries live
        // inside .pre entries of SKATE3.WAD; THAW zone textures inside pak
        // entries of DATAP.WAD.
        var entries = result.Supported;
        var unsupported = result.Unsupported;
        var pending = new Queue<ArchiveAssetBackend>();
        pending.Enqueue(backend);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Dequeue();

            foreach (var archiveEntry in current.Entries)
            {
                ct.ThrowIfCancellationRequested();

                if (TextureTabTextureOperations.IsTextureFile(archiveEntry.Name))
                {
                    var source = new ArchiveAssetSource(current, archiveEntry);
                    if (OrdinalFileName.HasSuffix(archiveEntry.Name, ".gbc") &&
                        (archiveEntry.Size is not (1048576 or 2097152) ||
                         !GbcTextureCatalog.IsSupported(GbcTextureSourceCache.ReadCartridge(source, ct))))
                    {
                        unsupported.Add(new ScanSummaryDialog.UnsupportedFile(archiveEntry.Name,
                            "No source-proven image catalog for this GBC cartridge"));
                        continue;
                    }

                    if (Thps4J2MeSpriteFile.IsSpriteTable(archiveEntry.Name))
                    {
                        try
                        {
                            if (Thps4J2MeTextureSet.Read(source, ct).Count == 0) continue;
                        }
                        catch (InvalidDataException error)
                        {
                            unsupported.Add(new ScanSummaryDialog.UnsupportedFile(archiveEntry.Name, error.Message));
                            continue;
                        }
                    }
                    if (InfospaceImageBank.IsCandidateFileName(archiveEntry.Name) &&
                        !InfospaceImageBank.Parse(source.ReadBytes()).Success)
                    {
                        continue; // Other J2ME binary resources are not image candidates.
                    }

                    if (TextureSourceDecoding.IsSingleImageFileName(archiveEntry.Name))
                    {
                        var image = TextureSourceDecoding.ParseStandardImage(source, ct);
                        if (!image.Success)
                        {
                            unsupported.Add(new ScanSummaryDialog.UnsupportedFile(
                                archiveEntry.Name, image.ErrorMessage ?? "Invalid image"));
                            continue;
                        }
                    }

                    // Generic DAT names are safe only after the complete Aspyr
                    // dictionary has been consumed. Loose scans get this same
                    // gate from FormatProbeTexture; archive entries need it here.
                    if (Thps4PcDatTextureFile.IsCandidateFileName(archiveEntry.Name))
                    {
                        Ps2TexResult parsed;
                        try
                        {
                            parsed = Thps4PcDatTextureFile.Parse(source.ReadBytes());
                        }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or
                                                       UnauthorizedAccessException)
                        {
                            unsupported.Add(new ScanSummaryDialog.UnsupportedFile(
                                archiveEntry.Name,
                                $"Could not read THPS4 PC TEX dictionary: {ex.Message}"));
                            progress?.Report(entries.Count + unsupported.Count);
                            continue;
                        }

                        if (!parsed.Success)
                        {
                            unsupported.Add(new ScanSummaryDialog.UnsupportedFile(
                                archiveEntry.Name,
                                parsed.ErrorMessage ?? "Not a complete THPS4 PC TEX dictionary"));
                            progress?.Report(entries.Count + unsupported.Count);
                            continue;
                        }
                    }
                    else if (Thps4PcDatImageFile.IsCandidateFileName(archiveEntry.Name))
                    {
                        Ps2TexResult parsed;
                        try
                        {
                            parsed = Thps4PcDatImageFile.Parse(source.ReadBytes());
                        }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or
                                                       UnauthorizedAccessException)
                        {
                            unsupported.Add(new ScanSummaryDialog.UnsupportedFile(
                                archiveEntry.Name,
                                $"Could not read THPS4 PC IMG image: {ex.Message}"));
                            progress?.Report(entries.Count + unsupported.Count);
                            continue;
                        }

                        if (!parsed.Success)
                        {
                            unsupported.Add(new ScanSummaryDialog.UnsupportedFile(
                                archiveEntry.Name,
                                parsed.ErrorMessage ?? "Not a complete THPS4 PC IMG image"));
                            progress?.Report(entries.Count + unsupported.Count);
                            continue;
                        }
                    }

                    entries.Add(new PsxFileEntry
                    {
                        FileName = archiveEntry.Name,
                        Source = source,
                        RelativePath = Path.Join(parentDirectory, $"{current.DisplayPath}::{archiveEntry.FullName}"),
                        Format = TextureTabTextureOperations.ClassifyFormat(archiveEntry.Name)
                    });

                    progress?.Report(entries.Count);
                    continue;
                }

                if (!ArchiveTypeDetector.CanNest(archiveEntry.Name))
                {
                    continue;
                }

                var nested = lifetime.OpenNested(current, archiveEntry, ct);
                if (nested != null)
                {
                    pending.Enqueue(nested);
                }
            }
        }
    }

    private static ScanResult Sort(ScanResult result)
    {
        result.Supported.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));
        result.Unsupported.Sort(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.FileName, right.FileName));
        return result;
    }

    private static string MakeRelativePath(string file, string rootDir)
    {
        if (string.IsNullOrEmpty(rootDir))
        {
            return Path.GetFileName(file);
        }

        try
        {
            return Path.GetRelativePath(rootDir, file);
        }
        catch
        {
            return Path.GetFileName(file);
        }
    }

    public sealed record ScanResult(
        List<PsxFileEntry> Supported,
        List<ScanSummaryDialog.UnsupportedFile> Unsupported);
}
