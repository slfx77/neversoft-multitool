using NeversoftMultitool.Core.Formats.DiscImage;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Gob;
using NeversoftMultitool.Core.Formats.N64;
using NeversoftMultitool.Core.Formats.Nds;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Executes the same specialized archive extraction for GUI jobs and the portable CLI.</summary>
internal sealed class ArchiveExtractionOperation : IExecutableOperation<ArchiveExtractionRequest, ArchiveExtractionResult>
{
    /// <summary>Runs the legacy synchronous extractor on the caller's worker or command context.</summary>
    /// <param name="request">The captured source interpretation, output and progress callback.</param>
    /// <param name="cancellationToken">Cancels before extraction and at the existing format-specific boundaries.</param>
    /// <returns>A completed task after all callbacks finish, retaining the historical progress count.</returns>
    /// <remarks>The caller retains responsibility for any borrowed ZIP job lease; path-based extractors close their own handles.</remarks>
    /// <exception cref="OperationCanceledException">The caller cancels before or during a supported extraction boundary.</exception>
    public Task<ArchiveExtractionResult> ExecuteAsync(ArchiveExtractionRequest request,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Execute(request, cancellationToken));

    /// <summary>Dispatches a captured input without changing naming, skip rules, companions or failure behavior.</summary>
    /// <param name="request">The complete request; the caller owns admission, listing and result presentation.</param>
    /// <param name="cancellationToken">The original caller token, forwarded without replacement.</param>
    /// <returns>The original processed-entry count after successful extraction.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="ArgumentException">A retained ZIP lease belongs to a different route or naming path.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The format does not name an existing extraction route.</exception>
    /// <exception cref="OperationCanceledException">Extraction is canceled; previously written files remain available.</exception>
    internal static ArchiveExtractionResult Execute(ArchiveExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.RetainedZip is { } retained && (request.Format != ArchiveExtractionFormat.Zip ||
            !string.Equals(request.InputPath, retained.InputPath, StringComparison.Ordinal)))
        {
            throw new ArgumentException("A retained ZIP lease must match its original route and naming path.", nameof(request));
        }
        var processed = 0;
        var input = request.InputPath;
        var output = request.OutputDirectory;
        Action<int, int> progress = (current, total) =>
        {
            processed = current;
            request.Progress?.Invoke(current, total);
        };

        switch (request.Format)
        {
            case ArchiveExtractionFormat.Wad: WadArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Pkr: PkrArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Ddx: DdxArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Bon: BonArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.CompressedPre: CompressedPreArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Pre: PreArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Pak: PakArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Zip:
                if (request.RetainedZip is { } zip)
                {
                    zip.Extract(output, progress, cancellationToken);
                }
                else
                {
                    QZipArchive.ExtractFiles(input, output, progress, cancellationToken);
                }
                break;
            case ArchiveExtractionFormat.Jar: JarArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.J2meResource: J2MeResourceArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Zodiac: ZodiacArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Jamdat: JamdatArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Dtrz: DtrzArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Cut: CutArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Disc: DiscImageArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.N64: N64RomArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Nds: NdsRomArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Gob: GobArchive.ExtractFiles(input, output, progress, cancellationToken); break;
            case ArchiveExtractionFormat.Gba:
                GbaLevelCarver.ExtractFiles(input, output, cancellationToken);
                processed = request.ListedEntryCount;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(request), request.Format, "Unknown archive extraction route.");
        }

        return new ArchiveExtractionResult(processed);
    }
}
