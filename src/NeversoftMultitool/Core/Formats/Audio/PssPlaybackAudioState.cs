// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Describes private-audio admission without interpreting a failed ADS probe as silence.</summary>
internal enum PssPlaybackAudioState
{
    /// <summary>The complete packet listing contains video and no recognized or unclassified audio-like packets.</summary>
    Absent,
    /// <summary>The selected private stream has a valid ADS header and a supported nonempty sample layout.</summary>
    SupportedAds,
    /// <summary>The selected ADS header is valid, but its codec is not implemented by the application.</summary>
    UnsupportedAds,
    /// <summary>MPEG audio, unrecognized private packets, program maps, or unqualified packet extents prevent admission.</summary>
    OtherAudio,
    /// <summary>The packet listing, selected ADS data, or inspected timestamp header is malformed.</summary>
    Malformed
}
