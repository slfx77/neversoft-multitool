// SPDX-License-Identifier: 0BSD

using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Core.Formats.Video;
using Slfx77.Multitool.Media.Processes;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

/// <summary>
///     The Video view's metadata probe, moved from its operations unchanged: the duration and resolution of a loose
///     video, read from the game headers of STR and VID1 and otherwise by Windows, with ffprobe after an explicit
///     Windows codec refusal; and its size caption. <see cref="FilesVideoPreview" /> shows them below the player.
/// </summary>
internal static class FilesVideoMetadata
{
    private const string ProbeInputRetirementKey = "FilesVideoMetadata.ProbeInputRetirement";
    private const string ProbeCleanupFailureKey = "FilesVideoMetadata.ProbeCleanupFailure";
    private const string ProbeProjectedRetirementKey = "FilesVideoMetadata.ProbeProjectedRetirement";

    /// <summary>Reads game headers directly and otherwise tries installed Windows codecs, then ffprobe.</summary>
    /// <param name="path">The original loose input retained by the caller's exact source lease.</param>
    /// <param name="cancellationToken">Cancels header admission, Windows probing and the fallback process.</param>
    /// <returns>The established duration/resolution strings; unknown native fields remain empty.</returns>
    /// <remarks>
    ///     A read guard prevents mutation through both metadata attempts. Only an explicit Windows codec rejection
    ///     invokes ffprobe. Other read, malformed-input, timeout and native failures retain their original diagnostics.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The caller canceled preparation.</exception>
    /// <exception cref="InvalidDataException">The ordinary-format input fails its bounded content gate.</exception>
    internal static async Task<(string duration, string resolution)> ProbeFileAsync(string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        Exception? failure = null;
        (string duration, string resolution) result = (string.Empty, string.Empty);
        try
        {
            if (OrdinalFileName.HasExtension(path, ".str"))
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

    /// <summary>Retains pending native and codec-preparation work before its read guard and original source.</summary>
    /// <param name="error">The fully published original failure.</param>
    /// <returns>The existing ordered retry owner, or null for a probe failure without retained input.</returns>
    internal static IAsyncDisposable? GetProbeRetirement(Exception error)
        => AssetInputRetirement.GetRetirement(error, ProbeProjectedRetirementKey,
            [[WindowsFirstMediaInput.RetirementDataKey], [StreamingMediaProcess.RetirementDataKey],
             [ProbeInputRetirementKey]], []);

    /// <summary>The Video view's size caption: bytes, then KB, MB and GB with one decimal.</summary>
    /// <param name="bytes">The stored size.</param>
    /// <returns>The caption.</returns>
    internal static string FormatFileSize(long bytes)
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
