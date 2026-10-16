// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Admits original PSMF track layouts without inferring a decoded ATRAC presentation clock.</summary>
internal static class PsmfPlaybackPolicy
{
    /// <summary>Requires every proven original media kind while allowing installed Windows codecs to interpret the container.</summary>
    /// <param name="inspection">The completed header, packet and private-frame inventory over retained original bytes.</param>
    /// <returns>Kind-only requirements for the sole video and optional sole audio, or null for an unqualified layout.</returns>
    /// <exception cref="ArgumentNullException">The inspection is null.</exception>
    /// <exception cref="InvalidDataException">The original recognized source is malformed.</exception>
    /// <remarks>This policy does not establish custom-decoder priming, timestamp mapping or synchronization.</remarks>
    internal static MediaDecoderRequirements? GetRequirements(PsmfPlaybackInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        if (inspection.State == PsmfPlaybackState.Malformed)
        {
            throw new InvalidDataException(inspection.Diagnostic ?? "The PSMF container or private audio is malformed.");
        }
        if (inspection.State != PsmfPlaybackState.Eligible || inspection.VideoStreamId is not (>= 0xE0 and <= 0xEF))
        {
            return null;
        }
        if (inspection.Audio is null)
        {
            return inspection.PrivateStreamId is null
                ? new MediaDecoderRequirements([new MediaTrackRequirement(DecodedMediaKind.Video)])
                : null;
        }
        if (inspection.PrivateStreamId is not (<= 0x0F) ||
            inspection.Audio is not { HasAudio: true, FrameCount: > 0, SampleRate: > 0, Channels: > 0 } audio ||
            audio.PrivateStreamId != inspection.PrivateStreamId)
        {
            return null;
        }
        return new MediaDecoderRequirements([
            new MediaTrackRequirement(DecodedMediaKind.Video),
            new MediaTrackRequirement(DecodedMediaKind.Audio)
        ]);
    }

    /// <summary>Rejects native omissions or additional media kinds before late conversion uses its sole-track mapping.</summary>
    /// <param name="inspection">The strict inventory over the still-retained original PSMF.</param>
    /// <param name="tracks">Copied native occurrences from the failed playback attempt.</param>
    /// <returns>Whether the known kinds exactly match the proven original inventory.</returns>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    /// <exception cref="InvalidDataException">The original recognized source is malformed.</exception>
    /// <remarks>Native IDs and codec names use another namespace. The caller separately verifies enabled selections and source identity.</remarks>
    internal static bool MatchesNativeInventory(PsmfPlaybackInspection inspection, IReadOnlyList<DecodedMediaTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return GetRequirements(inspection) is not null &&
               tracks.All(track => Enum.IsDefined(track.Kind)) &&
               tracks.Count(track => track.Kind == DecodedMediaKind.Video) == 1 &&
               tracks.Count(track => track.Kind == DecodedMediaKind.Audio) == (inspection.Audio is null ? 0 : 1);
    }

    /// <summary>Checks the actual legacy conversion output against the complete original inventory.</summary>
    /// <param name="inspection">The strict inventory over retained original PSMF bytes.</param>
    /// <param name="tracks">Every stream actually reported in the converted cache file.</param>
    /// <returns>Whether the output contains exactly one H.264 video and the original zero or one AAC soundtrack.</returns>
    /// <exception cref="ArgumentNullException">Either argument is null.</exception>
    /// <exception cref="InvalidDataException">The original recognized source is malformed.</exception>
    internal static bool MatchesConvertedInventory(PsmfPlaybackInspection inspection, IReadOnlyList<FfmpegMediaProbeTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return GetRequirements(inspection) is not null &&
               tracks.All(track => track.Kind switch
               {
                   DecodedMediaKind.Video => track.CodecName == "h264",
                   DecodedMediaKind.Audio => track.CodecName == "aac",
                   _ => false
               }) &&
               tracks.Count(track => track.Kind == DecodedMediaKind.Video) == 1 &&
               tracks.Count(track => track.Kind == DecodedMediaKind.Audio) == (inspection.Audio is null ? 0 : 1);
    }
}
