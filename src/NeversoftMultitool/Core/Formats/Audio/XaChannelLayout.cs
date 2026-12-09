// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     The audio sectors of one XA channel and how the channel plays. A channel may switch between mono and stereo
///     sectors: Spider-Man's COMPILED.XA holds clips of both back to back in every channel, with no end-of-record mark
///     between them. Such a channel plays as stereo, and each mono sector goes to both sides, as the console's CD
///     decoder sends it. A channel whose sectors change sample rate cannot play as one track.
/// </summary>
/// <param name="Sectors">The channel's audio sectors.</param>
/// <param name="StereoSectors">Those whose coding byte is stereo.</param>
/// <param name="Coding">The first sector's coding byte.</param>
/// <param name="MixedRate">Whether a later sector's rate differs from the first sector's.</param>
internal readonly record struct XaChannelLayout(long Sectors, long StereoSectors, byte Coding, bool MixedRate)
{
    /// <summary>Whether the channel plays as stereo: at least one of its sectors is.</summary>
    internal bool IsStereo => StereoSectors > 0;

    /// <summary>One or two interleaved output channels.</summary>
    internal int Channels => IsStereo ? 2 : 1;

    /// <summary>The first sector's rate, 37800 or 18900 Hz.</summary>
    internal int SampleRate => RateOf(Coding);

    /// <summary>
    ///     The interleaved output samples: every sector decodes to <see cref="XaDecoder.SamplesPerSector" /> samples,
    ///     and a mono sector of a stereo channel twice as many once doubled.
    /// </summary>
    internal long Samples => IsStereo
        ? checked((Sectors * 2 - StereoSectors) * XaDecoder.SamplesPerSector)
        : checked(Sectors * XaDecoder.SamplesPerSector);

    /// <summary>The output frames.</summary>
    internal long Frames => Samples / Channels;

    /// <summary>The layout of a channel whose first audio sector has this coding.</summary>
    /// <param name="coding">The sector's coding byte.</param>
    /// <returns>One sector.</returns>
    internal static XaChannelLayout First(byte coding) => new(1, IsStereoCoding(coding) ? 1 : 0, coding, false);

    /// <summary>The layout with one more audio sector.</summary>
    /// <param name="coding">The sector's coding byte.</param>
    /// <returns>The extended layout.</returns>
    internal XaChannelLayout Add(byte coding) => this with
    {
        Sectors = Sectors + 1,
        StereoSectors = StereoSectors + (IsStereoCoding(coding) ? 1 : 0),
        MixedRate = MixedRate || RateOf(coding) != SampleRate
    };

    /// <summary>Refuses a channel that changes sample rate.</summary>
    /// <param name="stream">What the sectors are, for the message, such as "XA channel 2".</param>
    /// <exception cref="NotSupportedException">The sectors change rate.</exception>
    internal void RequireSingleRate(string stream)
    {
        if (MixedRate)
        {
            throw new NotSupportedException($"{stream} changes sample rate between sectors.");
        }
    }

    /// <summary>
    ///     The result of a conversion that wrote every channel but those that change rate: success when none does, else
    ///     a failure that names them by number and says how many other channels were written.
    /// </summary>
    /// <param name="refused">The channels left out, in ascending order.</param>
    /// <param name="written">The channels written.</param>
    /// <returns>The conversion's result.</returns>
    internal static AudioConvertResult ChannelsResult(IReadOnlyList<byte> refused, int written)
    {
        if (refused.Count == 0)
        {
            return new AudioConvertResult { Success = true, SamplesWritten = written };
        }

        var names = refused.Count == 1
            ? $"XA channel {refused[0]} changes"
            : $"XA channels {string.Join(", ", refused)} change";
        var message = written == 0
            ? $"{names} sample rate between sectors."
            : $"{names} sample rate between sectors and {(refused.Count == 1 ? "was" : "were")} not converted; " +
              $"{written} other channel{(written == 1 ? " was" : "s were")} written.";
        return new AudioConvertResult { SamplesWritten = written, ErrorMessage = message };
    }

    /// <summary>Whether a coding byte is stereo.</summary>
    /// <param name="coding">The coding byte.</param>
    /// <returns>True for stereo.</returns>
    internal static bool IsStereoCoding(byte coding) => (coding & 0x01) != 0;

    /// <summary>The rate a coding byte selects.</summary>
    /// <param name="coding">The coding byte.</param>
    /// <returns>18900 or 37800 Hz.</returns>
    internal static int RateOf(byte coding) => (coding & 0x04) != 0 ? 18900 : 37800;
}
