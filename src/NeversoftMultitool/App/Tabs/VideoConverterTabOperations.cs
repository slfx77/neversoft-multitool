using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Media.Processes;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

internal static class VideoConverterTabOperations
{
    public static bool IsVideoFile(string path)
    {
        // Ffmpeg-backed formats use the shared suffix registry. VID and STR
        // have their own in-process decoders, while TGR additionally needs a
        // content check because Neversoft also used that extension for data.
        return (FfmpegVideoFormats.HasVideoSuffix(path)
                && (!OrdinalFileName.HasExtension(path, ".tgr") || FfmpegVideoFormats.IsBink(path))
                && (!OrdinalFileName.HasExtension(path, ".smo") || FfmpegVideoFormats.IsThps4PcSmo(path)))
               || OrdinalFileName.HasExtension(path, ".vid")
               || OrdinalFileName.HasExtension(path, ".str");
    }

    /// <summary>
    ///     Archive-backed counterpart to <see cref="IsVideoFile(string)" />.
    ///     Uses bounded TGR/SMO content gates and preserves other formats' name-only admission.
    /// </summary>
    /// <param name="source">The original occurrence protected by the caller's source lease.</param>
    /// <param name="cancellationToken">Cancels discovery and is forwarded unchanged.</param>
    /// <returns>Whether the source satisfies the established archive-video gate.</returns>
    /// <remarks>Cleanup failures propagate with the owning gate's retryable retirement marker.</remarks>
    public static ValueTask<bool> IsVideoFileAsync(AssetSource source, CancellationToken cancellationToken = default)
        => ArchiveVideoAdmission.IsVideoAsync(source, cancellationToken);

    /// <summary>Discovers the original loose-video set without requesting cancellation.</summary>
    /// <param name="inputDir">The existing recursive filesystem root.</param>
    /// <returns>Accepted paths deduplicated and ordered by their original relative paths.</returns>
    /// <exception cref="IOException">Filesystem enumeration fails.</exception>
    /// <exception cref="UnauthorizedAccessException">The selected tree cannot be enumerated.</exception>
    public static IEnumerable<string> FindVideoFiles(string inputDir)
        => LooseVideoDiscovery.FindVideoFiles(inputDir);

    /// <summary>Discovers loose videos while observing the existing source owner's cancellation.</summary>
    /// <param name="inputDir">The original recursive filesystem root, without additional depth or count limits.</param>
    /// <param name="cancellationToken">Cancels before and after filesystem steps and video probes.</param>
    /// <returns>The original admitted, case-insensitively deduplicated and relative-path-ordered set.</returns>
    /// <remarks>Cancellation cannot interrupt a blocked filesystem call or the final in-memory ordering.</remarks>
    /// <exception cref="OperationCanceledException">The source owner cancels discovery.</exception>
    /// <exception cref="IOException">Filesystem enumeration fails.</exception>
    /// <exception cref="UnauthorizedAccessException">The selected tree cannot be enumerated.</exception>
    public static IEnumerable<string> FindVideoFiles(string inputDir, CancellationToken cancellationToken)
        => LooseVideoDiscovery.FindVideoFiles(inputDir, cancellationToken);

    internal static List<SfdFileEntry> ReadFolderEntries(string root, ExploreSourceLifetime? owner, CancellationToken token)
    {
        IEnumerable<string> loose;
        IReadOnlyList<ArchiveAssetSource> archived = [];
        if (owner is null)
        {
            loose = FindVideoFiles(root, token);
        }
        else
        {
            (loose, archived) = VideoCartridgeMovies.ReadFolder(root, owner, token);
        }

        var entries = loose.Select(path =>
        {
            token.ThrowIfCancellationRequested();
            return CreateEntry(path, root);
        }).ToList();
        if (archived.Count > 0)
        {
            entries.AddRange(archived.Select(movie => CreateEntryForArchiveEntry(movie, owner)));
            entries.Sort(static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));
        }

        return entries;
    }

    /// <summary>
    ///     Creates an entry without probing: recursive scans can hit hundreds of
    ///     files, and ffprobe spawns a process per file. Duration/resolution are
    ///     filled in by a background pass (see the tab's ProbeEntriesAsync).
    /// </summary>
    public static SfdFileEntry CreateEntry(string filePath, string inputDir)
    {
        var fileInfo = new FileInfo(filePath);

        return new SfdFileEntry
        {
            FileName = Path.GetFileName(filePath),
            FilePath = filePath,
            SizeDisplay = FormatFileSize(fileInfo.Length),
            Source = new FileSystemAssetSource(filePath),
            RelativePath = Path.GetRelativePath(inputDir, filePath)
        };
    }

    /// <summary>
    ///     Creates an entry for an archive-backed video. We skip ffprobe during
    ///     scan to avoid spawning a process per archive entry; duration/resolution
    ///     remain empty and get populated the first time the user previews.
    /// </summary>
    internal static SfdFileEntry CreateEntryForArchiveEntry(ArchiveAssetSource source,
        ExploreSourceLifetime? cartridgeOwner = null)
    {
        var archiveEntry = source.Entry;
        return new SfdFileEntry
        {
            FileName = archiveEntry.Name,
            FilePath = source.DisplayName,
            DurationDisplay = "",
            ResolutionDisplay = "",
            SizeDisplay = FormatFileSize(archiveEntry.Size),
            Source = source,
            CartridgeOwner = cartridgeOwner,
            // The full in-archive path is the stable identity used when two
            // entries share a leaf/output stem. Do not hash the archive's
            // absolute filesystem location into otherwise identical results.
            RelativePath = cartridgeOwner is null ? archiveEntry.FullName
                : VideoCartridgeMovies.RelativePath(cartridgeOwner.Snapshot.Source, source)
        };
    }

    public static bool IsStrFormat(string path)
    {
        return OrdinalFileName.HasExtension(path, ".str");
    }

    public static bool IsVidFormat(string path)
    {
        return OrdinalFileName.HasExtension(path, ".vid");
    }

    public static bool IsFfmpegPassthroughFormat(string path)
    {
        return FfmpegVideoFormats.HasVideoSuffix(path);
    }

    /// <summary>Delegates the original loose STR prefix gate to the portable discovery implementation.</summary>
    /// <param name="path">The original file to inspect.</param>
    /// <returns>Whether the sixteen-byte prefix satisfies the existing non-AFS gate.</returns>
    public static bool IsStrVideoFile(string path) => LooseVideoDiscovery.IsStrVideoFile(path);

    /// <summary>Delegates complete VID1 admission without requesting cancellation.</summary>
    /// <param name="path">The original physical file, retaining its filename variant identity.</param>
    /// <returns>Whether the complete existing VID1 census is valid.</returns>
    public static bool IsVidVideoFile(string path) => LooseVideoDiscovery.IsVidVideoFile(path);

    /// <summary>
    ///     SFD/PSS are MPEG program streams (pack header 00 00 01 BA). The sniff
    ///     keeps unrelated same-extension files (e.g. FontForge .sfd sources) out
    ///     of recursive scans over arbitrary folders.
    /// </summary>
    /// <param name="path">The original file whose bounded prefix is inspected.</param>
    /// <returns>Whether the complete supported MPEG pack header begins the file.</returns>
    public static bool IsMpegPsVideoFile(string path) => LooseVideoDiscovery.IsMpegPsVideoFile(path);

    private const string ProbeInputRetirementKey = "VideoConverterTabOperations.ProbeInputRetirement";
    private const string ProbeCleanupFailureKey = "VideoConverterTabOperations.ProbeCleanupFailure";
    private const string ProbeProjectedRetirementKey = "VideoConverterTabOperations.ProbeProjectedRetirement";

    /// <summary>Inspects game-header formats directly and otherwise tries installed Windows codecs before ffprobe.</summary>
    /// <param name="path">The original loose input retained by the caller's exact source lease.</param>
    /// <param name="cancellationToken">Cancels header admission, Windows probing and the legacy fallback process.</param>
    /// <returns>The established duration/resolution strings; unknown native fields remain empty.</returns>
    /// <remarks>A read guard prevents mutation through both metadata attempts. Only an explicit Windows codec rejection
    /// invokes ffprobe. Other read, malformed-input, timeout and native failures retain their original diagnostics.</remarks>
    /// <exception cref="OperationCanceledException">The caller canceled preparation.</exception>
    /// <exception cref="InvalidDataException">The ordinary-format input fails its existing bounded content gate.</exception>
    public static async Task<(string duration, string resolution)> ProbeFileAsync(string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        Exception? failure = null;
        (string duration, string resolution) result = (string.Empty, string.Empty);
        try
        {
            if (IsStrFormat(path))
            {
                var probe = StrConverter.Probe(path);
                result = (probe?.DurationDisplay ?? string.Empty, probe?.ResolutionDisplay ?? string.Empty);
            }
            else if (OrdinalFileName.HasExtension(path, ".vid"))
            {
                var probe = Vid1VideoConverter.Probe(path, cancellationToken);
                result = (probe?.DurationDisplay ?? string.Empty, probe?.ResolutionDisplay ?? string.Empty);
            }
            else
            {
                if (!await FfmpegVideoFormats.IsPosterInputAsync(guard, Path.GetFileName(path), cancellationToken)
                        .ConfigureAwait(false))
                {
                    throw new InvalidDataException("The captured video does not match its supported metadata format.");
                }
                try
                {
                    var metadata = await NativeFileMediaProbe.ReadAsync(Path.GetFullPath(path), cancellationToken)
                        .ConfigureAwait(false);
                    var display = new SfdProbeResult
                    {
                        Duration = metadata.Duration ?? TimeSpan.Zero,
                        Width = metadata.VideoWidth ?? 0,
                        Height = metadata.VideoHeight ?? 0
                    };
                    result = (metadata.Duration.HasValue ? display.DurationDisplay : string.Empty,
                        metadata.VideoWidth.HasValue ? display.ResolutionDisplay : string.Empty);
                }
                catch (NativeMediaUnsupportedException error)
                    when (error.Data[WindowsFirstMediaInput.RetirementDataKey] is not IAsyncDisposable)
                {
                    // This adapter preserves the existing PSS/PSMF audio interpretation when Windows lacks a codec.
                    var fallback = SfdConverter.Probe(path, cancellationToken);
                    result = (fallback?.DurationDisplay ?? string.Empty, fallback?.ResolutionDisplay ?? string.Empty);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception error) { failure = error; }
        if (failure is not null &&
            (failure.Data[WindowsFirstMediaInput.RetirementDataKey] is IAsyncDisposable ||
             failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable))
        {
            // Retain the guarded input behind pending native or custom-codec preparation cleanup.
            failure.Data[ProbeInputRetirementKey] = guard;
        }
        else
        {
            try { await guard.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup)
            {
                failure ??= cleanup;
                failure.Data[ProbeInputRetirementKey] = guard;
                if (!ReferenceEquals(failure, cleanup))
                {
                    failure.Data[ProbeCleanupFailureKey] = cleanup;
                }
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        return result;
    }

    /// <summary>Identifies pending native, codec-preparation or read-guard retirement without projecting or retrying owners.</summary>
    /// <param name="error">The completed original probe failure whose retirement markers are already published.</param>
    /// <returns>Whether subsequent native probes must wait for explicit input retirement.</returns>
    internal static bool HasPendingProbeRetirement(Exception error)
        => error.Data[WindowsFirstMediaInput.RetirementDataKey] is IAsyncDisposable
           || error.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable
           || error.Data[ProbeInputRetirementKey] is IAsyncDisposable;

    /// <summary>Retains pending native and codec-preparation work before its read guard and original source.</summary>
    /// <param name="error">The fully published original failure or aggregate captured by Shared.</param>
    /// <returns>The existing ordered retry owner, or null for a probe failure without retained input.</returns>
    internal static IAsyncDisposable? GetProbeRetirement(Exception error)
        => AssetInputRetirement.GetRetirement(error, ProbeProjectedRetirementKey,
            [[WindowsFirstMediaInput.RetirementDataKey], [StreamingMediaProcess.RetirementDataKey],
             [ProbeInputRetirementKey]], []);

    /// <summary>Delegates preview and export routing to the portable video operation adapter.</summary>
    /// <param name="path">The loose or staged input path.</param>
    /// <param name="outputDir">The captured destination directory.</param>
    /// <param name="progress">Optional converter progress.</param>
    /// <param name="previewQuality">The existing FFmpeg preview option.</param>
    /// <param name="outputStem">An explicit stem or null for default naming.</param>
    /// <param name="cancellationToken">Cancels converter work.</param>
    /// <returns>The unchanged format-specific result.</returns>
    public static SfdConvertResult ConvertFile(string path, string outputDir, IProgress<double>? progress = null,
        bool previewQuality = false, string? outputStem = null, CancellationToken cancellationToken = default)
        => VideoConversionOperation.ConvertFile(path, outputDir, progress, previewQuality, outputStem, cancellationToken);

    /// <summary>Delegates legacy source conversion without duplicating format routing in the GUI.</summary>
    /// <param name="entry">The original source occurrence whose resources remain borrowed.</param>
    /// <param name="outputDir">The captured output directory.</param>
    /// <param name="progress">Optional converter progress.</param>
    /// <param name="outputStem">An explicit planned stem or null.</param>
    /// <param name="cancellationToken">Cancels converter work.</param>
    /// <returns>The unchanged format-specific result.</returns>
    public static SfdConvertResult ConvertFromSource(SfdFileEntry entry, string outputDir,
        IProgress<double>? progress = null, string? outputStem = null, CancellationToken cancellationToken = default)
        => VideoConversionOperation.ConvertFromSource(entry.Source, entry.FileName, outputDir,
            progress, outputStem, cancellationToken);

    public static string FormatTime(TimeSpan ts)
    {
        return TimeDisplay.Format(ts);
    }

    public static string FormatFileSize(long bytes)
    {
        return bytes switch
        {
            >= 1_073_741_824 => $"{bytes / 1_073_741_824.0:F1} GB",
            >= 1_048_576 => $"{bytes / 1_048_576.0:F1} MB",
            >= 1_024 => $"{bytes / 1_024.0:F1} KB",
            _ => $"{bytes} B"
        };
    }
}
