using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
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

    public static IEnumerable<string> FindVideoFiles(string inputDir)
    {
        return Directory.EnumerateFiles(inputDir, "*", SearchOption.AllDirectories)
            .Where(static path => (OrdinalFileName.HasExtension(path, ".sfd") && IsMpegPsVideoFile(path))
                                  || (OrdinalFileName.HasExtension(path, ".pss") && IsMpegPsVideoFile(path))
                                  || OrdinalFileName.HasExtension(path, ".bik")
                                  || OrdinalFileName.HasSuffix(Path.GetFileName(path), ".bik.xen")
                                  && FfmpegVideoFormats.IsBink(path)
                                  || OrdinalFileName.HasSuffix(Path.GetFileName(path), ".pmf")
                                  && FfmpegVideoFormats.IsPsmf(path)
                                  || OrdinalFileName.HasExtension(path, ".tgr")
                                  && FfmpegVideoFormats.IsBink(path)
                                  || OrdinalFileName.HasExtension(path, ".smo")
                                  && FfmpegVideoFormats.IsThps4PcSmo(path)
                                  || (OrdinalFileName.HasExtension(path, ".vid") && IsVidVideoFile(path))
                                  || (OrdinalFileName.HasExtension(path, ".str") && IsStrVideoFile(path)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => Path.GetRelativePath(inputDir, path), StringComparer.OrdinalIgnoreCase);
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
    public static SfdFileEntry CreateEntryForArchiveEntry(
        ArchiveAssetBackend backend, Core.Formats.Archives.ArchiveEntry archiveEntry)
    {
        var source = new ArchiveAssetSource(backend, archiveEntry);
        return new SfdFileEntry
        {
            FileName = archiveEntry.Name,
            FilePath = source.DisplayName,
            DurationDisplay = "",
            ResolutionDisplay = "",
            SizeDisplay = FormatFileSize(archiveEntry.Size),
            Source = source,
            // The full in-archive path is the stable identity used when two
            // entries share a leaf/output stem. Do not hash the archive's
            // absolute filesystem location into otherwise identical results.
            RelativePath = archiveEntry.FullName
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

    public static bool IsStrVideoFile(string path)
    {
        if (!BinaryProbeReader.TryReadHeader(path, 16, out var header, out var bytesRead) || bytesRead < 16)
        {
            return false;
        }

        return !(header[0] == 'A' && header[1] == 'F' && header[2] == 'S' && header[3] == 0);
    }

    public static bool IsVidVideoFile(string path)
    {
        return Vid1VideoConverter.Probe(path) != null;
    }

    /// <summary>
    ///     SFD/PSS are MPEG program streams (pack header 00 00 01 BA). The sniff
    ///     keeps unrelated same-extension files (e.g. FontForge .sfd sources) out
    ///     of recursive scans over arbitrary folders.
    /// </summary>
    public static bool IsMpegPsVideoFile(string path)
    {
        return MpegProgramStreamProbe.HasPackHeader(path);
    }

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
                var probe = Vid1VideoConverter.Probe(path);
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
