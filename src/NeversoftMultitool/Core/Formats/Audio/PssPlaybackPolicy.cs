// SPDX-License-Identifier: 0BSD

using System.Globalization;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Qualifies source layouts whose original engine playback clock and selected tracks are implemented.</summary>
internal static class PssPlaybackPolicy
{
    /// <summary>The exact implemented ADS interpretation and engine co-start revision.</summary>
    internal const string EnginePcmCodec = "pss-ads-pcm16-engine-co-start-v1";

    /// <summary>Recognizes original PSS naming without applying the PS2 profile to unrelated program streams.</summary>
    /// <param name="input">The immutable prepared source and its original basename.</param>
    /// <returns>Whether the original or prepared suffix identifies PSS for subsequent strict content inspection.</returns>
    internal static bool IsPss(MediaDecoderInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Path.GetExtension(input.OriginalFileName).Equals(".pss", StringComparison.OrdinalIgnoreCase) ||
               Path.GetExtension(input.PreparedPath).Equals(".pss", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Requires every implemented selected occurrence without inferring audio absence or a clock from PES PTS.</summary>
    /// <param name="inspection">The completed strict packet and selected ADS inspection.</param>
    /// <returns>Verified required kinds and identities, or null when the existing conversion route remains necessary.</returns>
    /// <exception cref="InvalidDataException">The recognized packet listing or selected ADS stream is malformed.</exception>
    internal static MediaDecoderRequirements? GetRequirements(PssPlaybackAudioInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        if (inspection.State == PssPlaybackAudioState.Malformed)
        {
            throw new InvalidDataException(inspection.Diagnostic ?? "The PSS packet or audio layout is malformed.");
        }
        if (inspection.FirstVideoStreamId is not (>= 0xe0 and <= 0xef) ||
            inspection.HasAdditionalVideoStreams || inspection.HasAdditionalPrivateAudioStreams ||
            inspection.HasOtherAudioLikePackets)
        {
            return null;
        }
        if (inspection.State == PssPlaybackAudioState.Absent && inspection.SelectedPrivateStreamId is null)
        {
            return new MediaDecoderRequirements([new MediaTrackRequirement(DecodedMediaKind.Video)]);
        }
        if (inspection.State != PssPlaybackAudioState.SupportedAds || inspection.OriginalAdsCodec != 1 ||
            inspection.SelectedPrivateStreamId != 0xa0 || !inspection.HasEnginePrivatePrefix ||
            inspection.Audio is not { SampleRate: 48000, Channels: 2, Interleave: 512 })
        {
            return null;
        }

        return new MediaDecoderRequirements([
            new MediaTrackRequirement(DecodedMediaKind.Video, VideoNativeId(inspection.FirstVideoStreamId.Value),
                "mpeg2video"),
            new MediaTrackRequirement(DecodedMediaKind.Audio, "0xa0", EnginePcmCodec)
        ]);
    }

    /// <summary>Expresses the original MPEG video identity in FFmpeg's program-stream namespace.</summary>
    /// <param name="streamId">The qualified E0–EF PES video identity.</param>
    /// <returns>The invariant original container identity, such as 0x1e0.</returns>
    internal static string VideoNativeId(byte streamId)
    {
        return "0x1" + streamId.ToString("x2", CultureInfo.InvariantCulture);
    }
}
